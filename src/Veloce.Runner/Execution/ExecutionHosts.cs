using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Execution;

internal sealed record ExecutionProfile(string EngineRid, int Cores, string TargetKey, string RuntimeKey);

internal interface IExecutionHost
{
    ExecutionProfile Profile { get; }
    Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, EvidenceFiles files, Action<RunLine> onLine, CancellationToken ct);
}

internal interface IFlyHostProvider
{
    Task<IExecutionHost> ResolveAsync(Target.Fly target, Repository repo, OpponentRoster? opponents, OpeningSnapshot book, CancellationToken ct);
}

internal interface IFlyAdmin
{
    Task<ImageDigest> BuildImageAsync(Repository repo, FlyApp app, string tag, bool remote, Action<RunLine> onLine, CancellationToken ct);
    Task<IReadOnlyList<RunnerMachine>> StatusAsync(FlyApp app, CancellationToken ct);
    Task<IReadOnlyList<RunnerMachine>> CleanupAsync(FlyApp app, string? machineId, bool dryRun, CancellationToken ct);
}

internal interface IRemoteWorkerProtocol
{
    Task<int> ExecuteAsync(RunId id, Action<RunLine> onLine, CancellationToken ct);
}

internal sealed record RunnerMachine(string Id, string Name, string State, string Region, DateTimeOffset Deadline);

internal sealed class NotImplementedYetFlyService : IFlyHostProvider, IFlyAdmin, IRemoteWorkerProtocol
{
    public Task<IExecutionHost> ResolveAsync(Target.Fly target, Repository repo, OpponentRoster? opponents, OpeningSnapshot book, CancellationToken ct) =>
        throw Unavailable();

    public Task<ImageDigest> BuildImageAsync(Repository repo, FlyApp app, string tag, bool remote, Action<RunLine> onLine, CancellationToken ct) =>
        throw Unavailable();

    public Task<IReadOnlyList<RunnerMachine>> StatusAsync(FlyApp app, CancellationToken ct) => throw Unavailable();

    public Task<IReadOnlyList<RunnerMachine>> CleanupAsync(FlyApp app, string? machineId, bool dryRun, CancellationToken ct) => throw Unavailable();

    public Task<int> ExecuteAsync(RunId id, Action<RunLine> onLine, CancellationToken ct) => throw Unavailable();

    private static RunnerException Unavailable() => new("Fly execution is not available in this build.");
}

internal sealed class ExecutionHosts(IChildProcesses processes, TournamentWorker worker, IFlyHostProvider fly)
{
    public Task<IExecutionHost> ResolveAsync(RunRequest request, Repository repo, OpponentRoster? opponents, OpeningSnapshot book, CancellationToken ct) =>
        request.Target is Target.Fly target ? fly.ResolveAsync(target, repo, opponents, book, ct)
            : ResolveLocalAsync(repo, (request as RunRequest.Gauntlet)?.Roster, opponents, book, ct);

    private async Task<IExecutionHost> ResolveLocalAsync(Repository repo, RosterSelection? selection, OpponentRoster? opponents,
        OpeningSnapshot book, CancellationToken ct)
    {
        var rid = DetectRid();
        var fastchess = FindOnPath("fastchess") ?? FindOnPath("fast-chess")
            ?? throw new RunnerException("fastchess was not found on PATH.");
        var fastchessHash = await EngineSources.Sha256Async(fastchess, ct);
        var cores = await DetectCoresAsync(ct);
        string? ordo = null;
        string? opponentsDirectory = null;
        if (opponents is not null)
        {
            ordo = FindOnPath("ordo") ?? throw new RunnerException("ordo was not found on PATH.");
            opponentsDirectory = selection?.LocalOpponentsDirectory is { } directory ? Path.GetFullPath(directory)
                : Path.Combine(repo.Root, "artifacts", "runner", "opponents");
            foreach (var opponent in opponents.Engines)
            {
                var executable = TournamentWorker.OpponentExecutable(opponentsDirectory, opponent.Id, rid);
                if (!File.Exists(executable))
                    throw new RunnerException($"Executable for '{opponent.PgnName}' not found at '{executable}'.");
            }
        }

        return new LocalHost(new ExecutionProfile(rid, cores, "local", $"{rid}:{fastchessHash[..16]}"),
            new WorkerEnvironment(fastchess, ordo, book.Path, opponentsDirectory, rid, cores), worker);
    }

    private static string DetectRid()
    {
        var platform = OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : null;
        var architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            _ => null
        };
        if (platform is null || architecture is null)
            throw new RunnerException($"Unsupported local runtime '{RuntimeInformation.RuntimeIdentifier}'.");

        return $"{platform}-{architecture}";
    }

    private async Task<int> DetectCoresAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsMacOS())
        {
            var count = await QueryAsync("/usr/sbin/sysctl", "-n", "hw.perflevel0.physicalcpu");
            if (count is not null)
                return count.Value;
        }
        else if (OperatingSystem.IsWindows())
        {
            foreach (var name in new[] { "pwsh", "powershell" })
                if (FindOnPath(name) is { } executable
                    && await QueryAsync(executable, "-NoProfile", "-NonInteractive", "-Command",
                        "(Get-CimInstance Win32_Processor | Measure-Object -Property NumberOfCores -Sum).Sum") is { } count)
                    return count;
        }

        return Environment.ProcessorCount;

        async Task<int?> QueryAsync(string executable, params string[] args)
        {
            var start = new ProcessStartInfo(executable);
            foreach (var argument in args)
                start.ArgumentList.Add(argument);
            try
            {
                var result = await processes.CaptureAsync(start, ct);
                ct.ThrowIfCancellationRequested();
                return MatchValidation.Succeeded(result.Exit) && int.TryParse(result.StandardOutput, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var cores) && cores > 0 ? cores : null;
            }
            catch (RunnerException)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }
    }

    private static string? FindOnPath(string name)
    {
        if (OperatingSystem.IsWindows())
            name += ".exe";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var path = Path.GetFullPath(Path.Combine(directory.Trim('"'), name));
            if (File.Exists(path) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path)
                & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0))
                return path;
        }

        return null;
    }
}

internal sealed class LocalHost(ExecutionProfile profile, WorkerEnvironment environment, TournamentWorker worker) : IExecutionHost
{
    public ExecutionProfile Profile { get; } = profile;

    public Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, EvidenceFiles files, Action<RunLine> onLine, CancellationToken ct) =>
        worker.ExecuteAsync(job, environment, files, onLine, ct);
}
