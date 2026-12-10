#!/usr/bin/env dotnet
#:include Shell.cs
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

const int MoveTime = 300;
const int Hash = 16;
const int WarmUpBenches = 2;
const double MinMedianRatio = 1.015;
const double MinAgreeingShare = 0.8;

var runs = args.Length > 0 ? int.Parse(args[0]) : 9;
var threads = args.Length > 1 ? int.Parse(args[1]) : 1;
var startLoad = ReportLoad("start");
var candidate = Shell.Publish("candidate");
var baseline = Shell.Publish("baseline");
var fens = File.ReadLines(Path.Combine(Shell.Root, "src/Veloce/Engine/BenchPositions.cs"))
    .Select(line => Regex.Match(line, """^\s*"(.+)",$""")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToArray();

if (threads > 1)
    Console.WriteLine($"{threads} threads, Hash {Hash}, {fens.Length} bench positions at movetime {MoveTime}. Nodes vary between runs, so only nps is compared.");

long? firstNodes = null;
var pairs = new List<(double Candidate, double Baseline)>();
for (var run = 1; run <= runs; run++)
    pairs.Add((Measure(run, "candidate", candidate), Measure(run, "baseline", baseline)));
if (threads == 1)
    Console.WriteLine($"nodes: {firstNodes} on every run");

var candidateMedian = Describe("candidate", pairs.Select(p => p.Candidate));
var baselineMedian = Describe("baseline", pairs.Select(p => p.Baseline));
Console.WriteLine($"median difference: {(candidateMedian / baselineMedian - 1) * 100:+0.00;-0.00}%");

var ratios = pairs.Select(p => p.Candidate / p.Baseline).ToArray();
for (var i = 0; i < runs; i++)
    Console.WriteLine($"pair {i + 1} ratio: {ratios[i]:0.0000}");
var medianRatio = Median(ratios);
var faster = ratios.Count(r => r > 1);
var slower = ratios.Count(r => r < 1);
var required = (int)Math.Ceiling(MinAgreeingShare * runs);
Console.WriteLine($"median ratio: {medianRatio:0.0000}, candidate faster in {faster}/{runs} pairs, slower in {slower}/{runs}, {required} needed");

if (medianRatio >= MinMedianRatio && faster >= required)
    Console.WriteLine($"speedup: median ratio is at least {MinMedianRatio} and the candidate is faster in at least {required} of {runs} pairs");
else if (medianRatio <= 1 / MinMedianRatio && slower >= required)
    Console.WriteLine($"slowdown: median ratio is at most 1/{MinMedianRatio} and the candidate is slower in at least {required} of {runs} pairs");
else
    Console.WriteLine($"inconclusive: needs median ratio of at least {MinMedianRatio} (or at most 1/{MinMedianRatio}) with at least {required} of {runs} pairs agreeing");

var endLoad = ReportLoad("end");
var busyLoad = Environment.ProcessorCount / 4.0;
if (startLoad >= busyLoad || endLoad - threads >= busyLoad)
    Console.WriteLine($"warning: other load reached a quarter of the {Environment.ProcessorCount} logical cores and can skew nps. Rerun an inconclusive or small result on an idle machine.");

double Measure(int run, string side, string engine)
{
    var (nodes, nps) = threads > 1 ? ThreadedBench(engine) : SingleThreadBench(engine);
    Console.WriteLine($"run {run} {side}: {nodes} nodes {nps} nps");
    if (threads == 1 && (firstNodes ??= nodes) != nodes)
    {
        Console.WriteLine("bench changed: nps comparison is not valid, run SPRT");
        Environment.Exit(0);
    }
    return nps;
}

static (long Nodes, long Nps) SingleThreadBench(string engine)
{
    using var process = StartUci(engine);
    for (var i = 0; i <= WarmUpBenches; i++)
        process.StandardInput.WriteLine("bench");
    process.StandardInput.WriteLine("quit");
    var bench = Regex.Matches(process.StandardOutput.ReadToEnd(), @"^Bench: (\d+) nodes (\d+) nps", RegexOptions.Multiline).LastOrDefault()
        ?? Shell.Fail<Match>($"{engine} printed no Bench line.");
    return (long.Parse(bench.Groups[1].Value), long.Parse(bench.Groups[2].Value));
}

(long Nodes, long Nps) ThreadedBench(string engine)
{
    using var process = StartUci(engine);
    long lastNodes = 0, lastTime = 0, nodes = 0, time = 0;
    Send("uci");
    ReadUntil("uciok");
    Send($"setoption name Hash value {Hash}");
    Send($"setoption name Threads value {threads}");
    foreach (var fen in fens)
    {
        Send("ucinewgame");
        Send("isready");
        ReadUntil("readyok");
        lastNodes = lastTime = 0;
        Send($"position fen {fen}");
        Send($"go movetime {MoveTime}");
        ReadUntil("bestmove");
        nodes += lastNodes;
        time += lastTime;
    }
    Send("quit");
    process.WaitForExit();
    return (nodes, (long)Math.Round(nodes * 1000.0 / Math.Max(1, time)));

    void Send(string line) => process.StandardInput.WriteLine(line);

    void ReadUntil(string prefix)
    {
        while (process.StandardOutput.ReadLine() is { } line)
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
                return;
            if (Regex.Match(line, @" nodes (\d+) .*time (\d+)") is { Success: true } info)
                (lastNodes, lastTime) = (long.Parse(info.Groups[1].Value), long.Parse(info.Groups[2].Value));
        }
        Shell.Fail<string>($"Engine exited while waiting for '{prefix}'.");
    }
}

static double? ReportLoad(string when)
{
    var fields = OperatingSystem.IsMacOS() ? Shell.Run("sysctl", "-n", "vm.loadavg").Trim('{', '}', ' ', '\n').Split(' ')
        : OperatingSystem.IsLinux() ? File.ReadAllText("/proc/loadavg").Split(' ')
        : null;
    if (fields is null)
        return null;
    var load = double.Parse(fields[0], CultureInfo.InvariantCulture);
    Console.WriteLine($"load average at {when}: {load:0.00} (1 minute), {Environment.ProcessorCount} logical cores");
    return load;
}

static Process StartUci(string engine) =>
    Process.Start(new ProcessStartInfo(engine) { RedirectStandardInput = true, RedirectStandardOutput = true })!;

static double Describe(string name, IEnumerable<double> nps)
{
    var sorted = nps.Order().ToArray();
    var median = Median(sorted);
    Console.WriteLine($"{name,-9}: median {median:N0} nps (min {sorted[0]:N0}, max {sorted[^1]:N0}, spread {sorted[^1] - sorted[0]:N0})");
    return median;
}

static double Median(IEnumerable<double> values)
{
    var sorted = values.Order().ToArray();
    var mid = sorted.Length / 2;
    return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
}
