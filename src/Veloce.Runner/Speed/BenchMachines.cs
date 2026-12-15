using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Speed;

internal enum EngineSide { Candidate, Baseline }

internal readonly record struct MachineLoad(double OneMinute, int LogicalCores)
{
    public static MachineLoad? Parse(string loadAverages, int logicalCores) =>
        loadAverages.Trim('{', '}', ' ', '\n').Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, ..]
            && double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var load)
            ? new MachineLoad(load, logicalCores)
            : null;

    public static MachineLoad? ParseRemote(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var loadLine, var coresLine]
            && int.TryParse(coresLine, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cores) && cores > 0
            ? Parse(loadLine, cores)
            : null;
}

internal interface IBenchMachine
{
    string Name { get; }
    string Label { get; }
    IChildConversation Start(EngineSide side, ImmutableArray<string> arguments, IReadOnlyDictionary<string, string>? environment = null);
    Task<MachineLoad?> ReadLoadAsync(CancellationToken ct);
    string WorkPath(string fileName);
    Task FetchAsync(string workPath, string destination, CancellationToken ct);
}

internal static class EngineSides
{
    public static string Directory(this EngineSide side) => side.ToString().ToLowerInvariant();
}

internal sealed class LocalBenchMachine(IChildProcesses processes, string engines, string scratch, string rid) : IBenchMachine
{
    public string Name => $"local {rid}";
    public string Label => "local";

    public IChildConversation Start(EngineSide side, ImmutableArray<string> arguments, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(Path.Combine(engines, side.Directory(), EngineSources.ExecutableName("Veloce.Uci", rid)));
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? ImmutableDictionary<string, string>.Empty)
            start.Environment[name] = value;

        return processes.Converse(start);
    }

    public async Task<MachineLoad?> ReadLoadAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsLinux())
            return MachineLoad.Parse(await File.ReadAllTextAsync("/proc/loadavg", ct), Environment.ProcessorCount);
        if (!OperatingSystem.IsMacOS())
            return null;

        var sysctl = await processes.CaptureAsync(new ProcessStartInfo("/usr/sbin/sysctl", ["-n", "vm.loadavg"]), ct);
        ct.ThrowIfCancellationRequested();
        return MatchValidation.Succeeded(sysctl.Exit) ? MachineLoad.Parse(sysctl.StandardOutput, Environment.ProcessorCount) : null;
    }

    public string WorkPath(string fileName) => Path.Combine(scratch, fileName);

    public Task FetchAsync(string workPath, string destination, CancellationToken ct)
    {
        var info = new FileInfo(workPath);
        if (!info.Exists || info.Length == 0)
            throw new RunnerException($"Engine did not write a trace file at '{workPath}'.");

        var partial = destination + ".partial";
        File.Move(workPath, partial, overwrite: true);
        File.Move(partial, destination);
        return Task.CompletedTask;
    }
}

internal sealed class SshBenchMachine : IBenchMachine
{
    private readonly IChildProcesses processes;
    private readonly RemoteMachine machine;
    private readonly RunId id;

    private SshBenchMachine(IChildProcesses processes, RemoteMachine machine, RunId id)
    {
        this.processes = processes;
        this.machine = machine;
        this.id = id;
    }

    public string Name => $"{machine.MachineType} {machine.Instance}";
    public string Label => machine.MachineType;

    public static async Task<T> RunAsync<T>(IChildProcesses processes, TimeProvider time, RemoteMachine machine, RunId id, string engines,
        bool withBaseline, string scratch, Func<IBenchMachine, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        var remaining = machine.AttachDeadline - time.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
            throw new RunnerException($"Remote speed run '{id}' reached the lease attach deadline before starting. Rerun with a larger --max-seconds.");

        var localArchive = Path.Combine(scratch, $"{id}.engines.tar.gz");
        var remoteArchive = $"{RemoteLayout.WorkRoot}/{id}.engines.tar.gz";
        var remoteDir = $"{RemoteLayout.WorkRoot}/{id}";
        using var limit = new CancellationTokenSource(remaining, time);
        using var attached = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            await RemoteJobProtocol.PackEnginesAsync(engines, withBaseline, localArchive, attached.Token);

            var upload = await processes.CaptureAsync(machine.Ssh.Upload(localArchive, remoteArchive), attached.Token);
            attached.Token.ThrowIfCancellationRequested();
            if (!MatchValidation.Succeeded(upload.Exit))
                throw new RunnerException($"Cannot upload engines to '{machine.Ssh.Address}' ({BenchProcedures.Describe(upload.Exit)}). {upload.StandardError.Trim()}".TrimEnd());

            var extract = await processes.CaptureAsync(
                machine.Ssh.Run($"mkdir -p {remoteDir} && tar -xzf {remoteArchive} -C {remoteDir} && rm -f {remoteArchive}"),
                attached.Token);
            attached.Token.ThrowIfCancellationRequested();
            if (!MatchValidation.Succeeded(extract.Exit))
                throw new RunnerException($"Cannot extract engines on '{machine.Ssh.Address}' ({BenchProcedures.Describe(extract.Exit)}). {extract.StandardError.Trim()}".TrimEnd());

            var stop = await processes.CaptureAsync(machine.Ssh.Run(RemoteLayout.StopStageWatchdog), attached.Token);
            attached.Token.ThrowIfCancellationRequested();
            if (stop.Exit is not { Code: 0 or 5, Signal: null, Canceled: false })
                throw new RunnerException($"Cannot stop the stage watchdog on '{machine.Ssh.Address}' ({BenchProcedures.Describe(stop.Exit)}). Refusing to measure. {stop.StandardError.Trim()}".TrimEnd());

            return await body(new SshBenchMachine(processes, machine, id), attached.Token);
        }
        catch (OperationCanceledException ex) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new RunnerException($"Remote speed run '{id}' reached the lease attach deadline. Rerun with a larger --max-seconds.", ex);
        }
        finally
        {
            File.Delete(localArchive);
        }
    }

    public IChildConversation Start(EngineSide side, ImmutableArray<string> arguments, IReadOnlyDictionary<string, string>? environment = null) =>
        processes.Converse(machine.Ssh.Run(FormatRemoteCommand(RemoteLayout.Artifact(id, $"{side.Directory()}/Veloce.Uci"), arguments, environment)));

    public async Task<MachineLoad?> ReadLoadAsync(CancellationToken ct)
    {
        var load = await processes.CaptureAsync(machine.Ssh.Run("cat /proc/loadavg && nproc"), ct);
        ct.ThrowIfCancellationRequested();
        return MatchValidation.Succeeded(load.Exit) ? MachineLoad.ParseRemote(load.StandardOutput) : null;
    }

    public string WorkPath(string fileName) => RemoteLayout.Artifact(id, fileName);

    public async Task FetchAsync(string workPath, string destination, CancellationToken ct)
    {
        var partial = destination + ".partial";
        File.Delete(partial);
        try
        {
            var download = await processes.CaptureAsync(machine.Ssh.Download(workPath, partial), ct);
            ct.ThrowIfCancellationRequested();
            var info = new FileInfo(partial);
            if (!MatchValidation.Succeeded(download.Exit) || !info.Exists || info.Length == 0)
                throw new RunnerException($"Cannot download '{workPath}' from '{machine.Ssh.Address}' ({BenchProcedures.Describe(download.Exit)}). {download.StandardError.Trim()}".TrimEnd());

            File.Move(partial, destination);
        }
        catch
        {
            File.Delete(partial);
            throw;
        }
    }

    internal static string FormatRemoteCommand(string executable, ImmutableArray<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var tokens = new List<string> { "exec" };
        if (environment is { Count: > 0 })
        {
            tokens.Add("env");
            foreach (var (name, value) in environment)
                tokens.Add(Quote($"{name}={value}"));
        }

        tokens.Add(Quote(executable));
        foreach (var argument in arguments)
            tokens.Add(Quote(argument));

        return string.Join(' ', tokens);
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
