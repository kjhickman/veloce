using System.Collections.Immutable;
using System.IO.Compression;
using Veloce.Runner.Domain;

namespace Veloce.Runner.Workspace;

internal sealed class OpeningBookStore(HttpClient http, TimeProvider timeProvider, ImmutableArray<PinnedBook> catalog)
{
    public static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);
    private const UnixFileMode WorldReadable = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    public async Task<string> LocalPathAsync(Repository repo, OpeningBook book, Action<RunLine> onLine, CancellationToken ct)
    {
        var committed = Path.Combine(repo.Root, "data", "openings", book.File);
        if (File.Exists(committed))
            return committed;

        var cache = Path.Combine(repo.MainRoot, "artifacts", "runner", "books");
        var cached = Path.Combine(cache, book.File);
        if (!File.Exists(cached))
        {
            var download = catalog.FirstOrDefault(pinned => pinned.Book == book)?.Download
                ?? throw new RunnerException($"Opening book {book.File} is not in data/openings and has no pinned download.");
            await FetchAsync(book, download, cache, onLine, ct);
        }

        return cached;
    }

    public async Task InstallAllAsync(string directory, Action<RunLine> onLine, CancellationToken ct)
    {
        foreach (var (_, book, download) in catalog)
        {
            var path = Path.Combine(directory, book.File);
            if (!File.Exists(path))
                await FetchAsync(book, download ?? throw new RunnerException($"Opening book {book.File} was not staged in '{directory}'."),
                    directory, onLine, ct);

            if (await EngineSources.Sha256Async(path, ct) != book.Sha256)
                throw new RunnerException($"Opening book '{path}' does not match the pinned SHA-256 of {book.File}.");

            onLine(new RunLine($"Installed opening book {book.Describe()}", false));
        }
    }

    private async Task FetchAsync(OpeningBook book, BookDownload download, string directory, Action<RunLine> onLine, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        var attempt = Path.Combine(directory, $"{book.File}.{Guid.NewGuid():N}");
        var zip = attempt + ".zip.partial";
        var extracted = attempt + ".partial";
        try
        {
            onLine(new RunLine($"Downloading opening book {book.File} from {download.ZipUrl}", false));
            await DownloadAsync(download.ZipUrl, zip, ct);
            var zipSha256 = await EngineSources.Sha256Async(zip, ct);
            if (zipSha256 != download.ZipSha256)
                throw new RunnerException($"Downloaded archive for {book.File} has SHA-256 {zipSha256}, but {download.ZipSha256} is pinned.");

            await using (var archive = await ZipFile.OpenReadAsync(zip, ct))
            {
                var entry = archive.GetEntry(book.File) ?? throw new RunnerException($"Archive {download.ZipUrl} has no entry {book.File}.");
                await entry.ExtractToFileAsync(extracted, ct);
            }

            var sha256 = await EngineSources.Sha256Async(extracted, ct);
            if (sha256 != book.Sha256)
                throw new RunnerException($"Extracted {book.File} has SHA-256 {sha256}, but {book.Sha256} is pinned.");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(extracted, WorldReadable);

            var published = Path.Combine(directory, book.File);
            try
            {
                File.Move(extracted, published, overwrite: false);
            }
            catch (IOException) when (File.Exists(published))
            {
            }

            onLine(new RunLine($"Verified opening book {book.File} at '{published}'", false));
        }
        finally
        {
            File.Delete(zip);
            File.Delete(extracted);
        }
    }

    private async Task DownloadAsync(Uri url, string path, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(DownloadTimeout, timeProvider);
        using var download = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, download.Token);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(download.Token);
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            await body.CopyToAsync(file, download.Token);
        }
        catch (HttpRequestException ex)
        {
            throw new RunnerException($"Cannot download {url}: {ex.Message}", ex);
        }
        catch (OperationCanceledException ex) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new RunnerException($"Downloading {url} took longer than {DownloadTimeout.TotalMinutes} minutes.", ex);
        }
    }
}
