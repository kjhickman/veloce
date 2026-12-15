using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;

namespace Veloce.Runner.Speed;

internal readonly record struct BenchSample(long Nodes, long Nps);

internal static partial class BenchProcedures
{
    public const int WarmUpBenches = 2;
    public const int ThreadedHashMegabytes = 16;
    public const int ThreadedMoveTimeMilliseconds = 300;
    public const string KernelLinePrefix = "NNUE kernel: ";
    public const string BenchPositionsFile = "src/Veloce/Engine/BenchPositions.cs";

    public static readonly ImmutableArray<string> KernelProbeArguments = ["bench", "1"];

    public static async Task<BenchSample> TimedBenchAsync(IChildConversation engine, CancellationToken ct)
    {
        BenchSample sample = default;
        for (var i = 0; i <= WarmUpBenches; i++)
        {
            await engine.SendAsync("bench", ct);
            sample = await ReadBenchAsync(engine, ct);
        }

        await QuitAsync(engine, ct);
        return sample;
    }

    public static async Task<BenchSample> ThreadedAsync(IChildConversation engine, int threads, ImmutableArray<string> fens, CancellationToken ct)
    {
        long lastNodes = 0, lastTime = 0, nodes = 0, time = 0;
        await engine.SendAsync("uci", ct);
        await ReadUntilAsync("uciok");
        await engine.SendAsync(Invariant($"setoption name Hash value {ThreadedHashMegabytes}"), ct);
        await engine.SendAsync(Invariant($"setoption name Threads value {threads}"), ct);
        foreach (var fen in fens)
        {
            await engine.SendAsync("ucinewgame", ct);
            await engine.SendAsync("isready", ct);
            await ReadUntilAsync("readyok");
            lastNodes = lastTime = 0;
            await engine.SendAsync($"position fen {fen}", ct);
            await engine.SendAsync(Invariant($"go movetime {ThreadedMoveTimeMilliseconds}"), ct);
            await ReadUntilAsync("bestmove");
            nodes += lastNodes;
            time += lastTime;
        }

        await QuitAsync(engine, ct);
        return new BenchSample(nodes, (long)Math.Round(nodes * 1000.0 / Math.Max(1, time)));

        async Task ReadUntilAsync(string prefix)
        {
            while (await engine.ReadLineAsync(ct) is { } line)
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                    return;
                if (InfoNodesAndTime().Match(line) is { Success: true } info)
                    (lastNodes, lastTime) = (long.Parse(info.Groups[1].Value, CultureInfo.InvariantCulture),
                        long.Parse(info.Groups[2].Value, CultureInfo.InvariantCulture));
            }

            var exit = await engine.CloseAsync(ct);
            throw new RunnerException($"Engine exited with {Describe(exit)} while waiting for '{prefix}'. {engine.StandardError}".TrimEnd());
        }
    }

    public static async Task<string?> ReadKernelAsync(IChildConversation probe, Action<RunLine>? onLine, CancellationToken ct)
    {
        string? kernel = null;
        while (await probe.ReadLineAsync(ct) is { } line)
        {
            onLine?.Invoke(new RunLine(line, false));
            if (kernel is null && line.StartsWith(KernelLinePrefix, StringComparison.Ordinal)
                && line[KernelLinePrefix.Length..].Trim() is { Length: > 0 } name && name.All(char.IsAsciiLetterOrDigit))
                kernel = name;
        }

        var exit = await probe.CloseAsync(ct);
        if (!MatchValidation.Succeeded(exit))
            throw new RunnerException($"The engine's bench ended with {Describe(exit)}. {probe.StandardError}".TrimEnd());

        return kernel;
    }

    public static IReadOnlyDictionary<string, string> EventPipeEnvironment(string tracePath) => new Dictionary<string, string>
    {
        ["DOTNET_EnableEventPipe"] = "1",
        ["DOTNET_EventPipeOutputPath"] = tracePath,
        ["DOTNET_EventPipeConfig"] = "Microsoft-DotNETCore-SampleProfiler:0xF00000000000:5,Microsoft-Windows-DotNETRuntime:0x4C14FCCBD:5"
    };

    public static ImmutableArray<string> ReadBenchPositions(string sourceRoot)
    {
        var fens = File.ReadLines(Path.Combine(sourceRoot, BenchPositionsFile))
            .Select(line => BenchPositionLine().Match(line)).Where(match => match.Success).Select(match => match.Groups[1].Value).ToImmutableArray();
        return fens.IsEmpty ? throw new RunnerException($"No bench positions found in '{BenchPositionsFile}'.") : fens;
    }

    private static async Task<BenchSample> ReadBenchAsync(IChildConversation engine, CancellationToken ct)
    {
        while (await engine.ReadLineAsync(ct) is { } line)
            if (BenchLine().Match(line) is { Success: true } bench)
                return new BenchSample(long.Parse(bench.Groups[1].Value, CultureInfo.InvariantCulture),
                    long.Parse(bench.Groups[2].Value, CultureInfo.InvariantCulture));

        var exit = await engine.CloseAsync(ct);
        throw new RunnerException($"Engine exited with {Describe(exit)} before printing a Bench line. {engine.StandardError}".TrimEnd());
    }

    private static async Task QuitAsync(IChildConversation engine, CancellationToken ct)
    {
        await engine.SendAsync("quit", ct);
        var exit = await engine.CloseAsync(ct);
        if (!MatchValidation.Succeeded(exit))
            throw new RunnerException($"Engine ended with {Describe(exit)} after quit. {engine.StandardError}".TrimEnd());
    }

    internal static string Describe(ChildExit exit) => exit.Canceled ? "cancellation"
        : exit.Code is { } code ? Invariant($"exit {code}") : exit.Signal ?? "unknown status";

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^Bench: (\d+) nodes (\d+) nps")]
    private static partial Regex BenchLine();

    [GeneratedRegex(@" nodes (\d+) .*time (\d+)")]
    private static partial Regex InfoNodesAndTime();

    [GeneratedRegex("""^\s*"(.+)",$""")]
    private static partial Regex BenchPositionLine();
}
