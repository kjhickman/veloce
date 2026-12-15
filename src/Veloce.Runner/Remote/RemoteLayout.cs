using System.Globalization;
using Veloce.Runner.Domain;

namespace Veloce.Runner.Remote;

internal static class RemoteLayout
{
    public const string EngineRid = "linux-x64";
    public const string User = "ubuntu";
    public const string WorkRoot = "/work";
    public const string ImageRoot = "/opt/veloce";
    public const string Script = ImageRoot + "/remote-job.sh";
    public const string Worker = ImageRoot + "/worker/Veloce.Runner";
    public const string Fastchess = "/usr/local/bin/fastchess";
    public const string Ordo = "/usr/local/bin/ordo";
    public const string StageWatchdogUnit = "veloce-stage-watchdog";
    public const string StopStageWatchdog = "sudo -n /usr/bin/systemctl stop " + StageWatchdogUnit + ".timer";

    public static string StagedUpload(RunId id, int attempt) =>
        string.Create(CultureInfo.InvariantCulture, $"{WorkRoot}/{id}.{attempt}.tar.gz.partial");

    public static string Artifact(RunId id, string name) => $"{WorkRoot}/{id}/{name}";

    public static string BooksDirectory(string imageRoot = ImageRoot) => Path.Combine(imageRoot, "books");

    public static string BookPath(string imageRoot, OpeningBook book) => Path.Combine(BooksDirectory(imageRoot), book.File);
}

internal interface IRemoteWorkerProtocol
{
    Task<int> ExecuteAsync(RunId id, Action<RunLine> onLine, CancellationToken ct);
}

internal sealed class JobBundle(RunId id, string path, DirectoryInfo scratch) : IDisposable
{
    public RunId Id { get; } = id;
    public string Path { get; } = path;

    public void Dispose()
    {
        if (scratch.Exists)
            scratch.Delete(recursive: true);
    }
}
