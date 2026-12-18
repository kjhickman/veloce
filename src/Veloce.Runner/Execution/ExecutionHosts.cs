using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Execution;

internal sealed record ExecutionProfile(string EngineRid, int Cores, string TargetKey, string RuntimeKey);

internal sealed record RemoteMachine(SshEndpoint Ssh, DateTimeOffset AttachDeadline, string MachineType, string Instance);

internal interface IMachineLease
{
    ExecutionProfile Profile { get; }
    Task<T> WithMachineAsync<T>(RunId id, Func<RemoteMachine, CancellationToken, Task<T>> body, Action<RunLine> onLine, CancellationToken ct);
}

internal interface IExecutionHost
{
    ExecutionProfile Profile { get; }
    Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, EvidenceFiles files, Action<RunLine> onLine, CancellationToken ct);
}

internal interface IRemoteProvider
{
    RemoteSpec ParseTarget(RemoteTargetOptions options);
    IExecutionHost Resolve(RemoteSpec spec, Repository repo, OpeningBook book);
    IMachineLease ResolveMachine(RemoteSpec spec, Repository repo, OpeningBook? book = null);
    Task<string> BuildImageAsync(Repository repo, SshCidr? sshCidr, Action<RunLine> onLine, CancellationToken ct);
    Task<IReadOnlyList<RemoteResource>> StatusAsync(CancellationToken ct);
    Task<IReadOnlyList<RemoteResource>> CleanupAsync(RemoteCleanup scope, bool dryRun, CancellationToken ct);
}

internal sealed class ExecutionHosts(IChildProcesses processes, TournamentWorker worker, IRemoteProvider remote, OpeningBookStore books)
{
    public Task<IExecutionHost> ResolveAsync(RunRequest request, Repository repo, OpponentRoster? opponents, Action<RunLine> onLine,
        CancellationToken ct) =>
        request.Target.Match(
            local: _ => ResolveLocalAsync(repo, request, opponents, onLine, ct),
            remote: target => Task.FromResult(remote.Resolve(target.Spec, repo, request.Book)));

    private async Task<IExecutionHost> ResolveLocalAsync(Repository repo, RunRequest request, OpponentRoster? opponents,
        Action<RunLine> onLine, CancellationToken ct)
    {
        var selection = (request as RunRequest.Gauntlet)?.Roster;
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

        var book = await books.LocalPathAsync(repo, request.Book, onLine, ct);
        var runner = Environment.ProcessPath ?? throw new RunnerException("Cannot locate the runner executable.");
        return new LocalHost(new ExecutionProfile(rid, cores, "local", $"{rid}:{fastchessHash[..16]}"),
            new WorkerEnvironment(fastchess, runner, ordo, book, opponentsDirectory, rid, cores), worker);
    }

    internal static string DetectRid()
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

    internal async Task<int> DetectCoresAsync(CancellationToken ct)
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

    internal static string? FindOnPath(string name)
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
