using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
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
