using System.Collections.Immutable;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Veloce.Runner.Domain;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Workspace;

public class OpeningBookStoreTests
{
    private static readonly byte[] EpdBytes = "rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq - 0 1\n"u8.ToArray();
    private static readonly byte[] Zip = CreateZip("remote.epd", EpdBytes);
    private static readonly OpeningBook Remote = new OpeningBook.Epd("remote.epd", Sha256(EpdBytes));
    private static readonly OpeningBook Committed = new OpeningBook.Pgn("committed.pgn", Sha256("committed"u8.ToArray()), 16);

    [Test]
    public async Task FirstLocalUseDownloadsOnceIntoTheMainCheckoutCacheSharedByWorktrees()
    {
        using var sandbox = new RunnerFixture();
        var main = Path.Combine(sandbox.Root, "main");
        var server = new BookServer(Zip);
        var store = Store(server);
        var lines = new List<RunLine>();

        var path = await store.LocalPathAsync(new Repository(Path.Combine(sandbox.Root, "worktree"), main), Remote, lines.Add, default);
        var again = await store.LocalPathAsync(new Repository(Path.Combine(sandbox.Root, "other worktree"), main), Remote, lines.Add, default);

        var cache = Path.Combine(main, "artifacts", "runner", "books");
        await Assert.That(path).IsEqualTo(Path.Combine(cache, "remote.epd"));
        await Assert.That(again).IsEqualTo(path);
        await Assert.That(server.Requests).IsEqualTo(1);
        await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(EpdBytes);
        await Assert.That(Directory.GetFiles(cache).SequenceEqual([path])).IsTrue();
        await Assert.That(lines.Any(line => line.Text == $"Verified opening book remote.epd at '{path}'")).IsTrue();
        if (!OperatingSystem.IsWindows())
            await Assert.That(File.GetUnixFileMode(path)).IsEqualTo((UnixFileMode)0x1a4);
    }

    [Test]
    public async Task ACommittedBookIsReadInPlaceWithoutDownloading()
    {
        using var sandbox = new RunnerFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        var committed = RunnerFixture.Write(repo.Root, "data/openings/remote.epd", "worktree copy");
        var server = new BookServer(Zip);

        var path = await Store(server).LocalPathAsync(repo, Remote, _ => { }, default);

        await Assert.That(path).IsEqualTo(committed);
        await Assert.That(server.Requests).IsEqualTo(0);
        await Assert.That(async () => await Store(server).LocalPathAsync(repo, Committed, _ => { }, default))
            .Throws<RunnerException>().WithMessageContaining("committed.pgn is not in data/openings and has no pinned download");
    }

    [Test]
    [Arguments("archive digest", "Downloaded archive for remote.epd has SHA-256")]
    [Arguments("content digest", "Extracted remote.epd has SHA-256")]
    [Arguments("missing entry", "has no entry remote.epd")]
    [Arguments("http error", "Cannot download https://books.test/remote.epd.zip")]
    public async Task ARejectedDownloadPublishesNothingAndLeavesNoPartialFiles(string failure, string diagnostic)
    {
        using var sandbox = new RunnerFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        var body = failure switch
        {
            "archive digest" => "not a zip archive"u8.ToArray(),
            "content digest" => CreateZip("remote.epd", "other positions\n"u8.ToArray()),
            "missing entry" => CreateZip("renamed.epd", EpdBytes),
            _ => null
        };
        var pinnedZip = failure is "content digest" or "missing entry" ? Sha256(body!) : Sha256(Zip);

        await Assert.That(async () => await Store(new BookServer(body), pinnedZip).LocalPathAsync(repo, Remote, _ => { }, default))
            .Throws<RunnerException>().WithMessageContaining(diagnostic);

        await Assert.That(Directory.EnumerateFileSystemEntries(Path.Combine(repo.MainRoot, "artifacts", "runner", "books")).Any()).IsFalse();
    }

    [Test]
    public async Task ConcurrentFirstUsesBothReturnTheOneVerifiedFile()
    {
        using var sandbox = new RunnerFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        var server = new BookServer(Zip, concurrentRequests: 2);
        var store = Store(server);

        var paths = await Task.WhenAll(store.LocalPathAsync(repo, Remote, _ => { }, default), store.LocalPathAsync(repo, Remote, _ => { }, default));

        await Assert.That(server.Requests).IsEqualTo(2);
        await Assert.That(paths[1]).IsEqualTo(paths[0]);
        await Assert.That(await File.ReadAllBytesAsync(paths[0])).IsEquivalentTo(EpdBytes);
        await Assert.That(Directory.GetFiles(Path.GetDirectoryName(paths[0])!).SequenceEqual([paths[0]])).IsTrue();
    }

    [Test]
    public async Task InstallAllDownloadsMissingBooksAndVerifiesEveryPinOnRepeat()
    {
        using var sandbox = new RunnerFixture();
        var books = Path.Combine(sandbox.Root, "books");
        RunnerFixture.Write(books, "committed.pgn", "committed");
        var server = new BookServer(Zip);
        var store = Store(server);

        await store.InstallAllAsync(books, _ => { }, default);
        await store.InstallAllAsync(books, _ => { }, default);

        await Assert.That(server.Requests).IsEqualTo(1);
        await Assert.That(Directory.GetFiles(books).Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual(["committed.pgn", "remote.epd"])).IsTrue();
        await Assert.That(await File.ReadAllBytesAsync(Path.Combine(books, "remote.epd"))).IsEquivalentTo(EpdBytes);
    }

    [Test]
    [Arguments(null, "committed.pgn was not staged")]
    [Arguments("edited", "does not match the pinned SHA-256 of committed.pgn")]
    public async Task InstallAllFailsWhenACommittedBookIsMissingOrDiffers(string? staged, string diagnostic)
    {
        using var sandbox = new RunnerFixture();
        var books = Directory.CreateDirectory(Path.Combine(sandbox.Root, "books")).FullName;
        if (staged is not null)
            RunnerFixture.Write(books, "committed.pgn", staged);

        await Assert.That(async () => await Store(new BookServer(Zip)).InstallAllAsync(books, _ => { }, default))
            .Throws<RunnerException>().WithMessageContaining(diagnostic);
    }

    private static OpeningBookStore Store(BookServer server, string? pinnedZip = null) =>
        new(new HttpClient(server), TimeProvider.System,
        [
            new PinnedBook("committed", Committed, null),
            new PinnedBook("remote", Remote, new BookDownload(new Uri("https://books.test/remote.epd.zip"), pinnedZip ?? Sha256(Zip)))
        ]);

    private static byte[] CreateZip(string entryName, byte[] content)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry(entryName).Open())
            entry.Write(content);

        return stream.ToArray();
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class BookServer(byte[]? body, int concurrentRequests = 1) : HttpMessageHandler
    {
        private readonly TaskCompletionSource allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int requests;

        public int Requests => requests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref requests) >= concurrentRequests)
                allArrived.TrySetResult();
            await allArrived.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);

            return body is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        }
    }
}
