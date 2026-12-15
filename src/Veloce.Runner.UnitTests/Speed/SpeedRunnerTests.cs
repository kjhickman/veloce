using System.Collections.Immutable;
using System.Diagnostics;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Speed;
using Veloce.Runner.UnitTests.Workspace;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Speed;

public class SpeedRunnerTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 15, 14, 30, 45, TimeSpan.Zero);

    [Test]
    public async Task LocalProfilePrintsPlanBeforePublishWritesTraceAndRunsDotnetTraceReport()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var clock = new FixedClock(FixedNow);
        var events = new List<string>();
        var lines = new List<RunLine>();
        ProcessStartInfo? reportCall = null;
        string? scratchEngineDir = null;
        var realGit = new ChildProcesses();
        var commands = new FakeProcesses
        {
            Capture = (start, ct, input) =>
            {
                if (start.FileName == "/usr/sbin/sysctl")
                    return Task.FromResult(new CapturedChild(RunnerFixture.Success, "8\n", ""));
                if (start.ArgumentList.Contains("--show-toplevel"))
                {
                    start.WorkingDirectory = fixture.Candidate;
                    start.ArgumentList[1] = fixture.Candidate;
                }

                return realGit.CaptureAsync(start, ct, input);
            },
            Stream = (start, onLine, _) =>
            {
                if (start.FileName == "dotnet" && start.ArgumentList[0] == "publish")
                {
                    events.Add("publish");
                    var output = start.ArgumentList[start.ArgumentList.IndexOf("--output") + 1];
                    scratchEngineDir = Path.GetDirectoryName(output);
                    RunnerFixture.Write(output, EngineSources.ExecutableName("Veloce.Uci", ExecutionHosts.DetectRid()), "apphost");
                    return Task.FromResult(RunnerFixture.Success);
                }

                if (start.FileName == "dotnet" && start.ArgumentList[0] == "tool")
                {
                    events.Add("report");
                    reportCall = start;
                    onLine(new RunLine("Top 25 Methods", false));
                    return Task.FromResult(RunnerFixture.Success);
                }

                throw new InvalidOperationException($"Unexpected stream: {start.FileName} {string.Join(' ', start.ArgumentList)}");
            },
            Conversation = start =>
            {
                events.Add("profile");
                var tracePath = start.Environment["DOTNET_EventPipeOutputPath"]!;
                File.WriteAllText(tracePath, "nettrace-bytes");
                return new FakeEngine(output: ["NNUE kernel: Vector128Kernel", "Bench: 123456 nodes 1400000 nps"]);
            }
        };

        var runner = CreateRunner(commands, clock);

        await runner.RunAsync(new SpeedRequest.Profile(12, new Target.Local()), line =>
        {
            if (line.Text.StartsWith("Launch plan:", StringComparison.Ordinal))
                events.Add("plan");
            lines.Add(line);
        }, default);

        var expectedTrace = Path.Combine(fixture.Candidate, "artifacts", "profiles",
            $"{clock.GetLocalNow():yyyyMMdd-HHmmss}-local-Vector128Kernel.nettrace");
        var printed = lines.Select(line => line.Text).ToList();
        await Assert.That(events.SequenceEqual(["plan", "publish", "profile", "report"])).IsTrue();
        await Assert.That(printed[0]).StartsWith("Launch plan: profile ");
        await Assert.That(printed[1]).IsEqualTo($"  candidate:   {fixture.CandidateCommit}");
        await Assert.That(printed.Any(line => line.StartsWith("  baseline:", StringComparison.Ordinal))).IsFalse();
        await Assert.That(printed).Contains("  workload:    bench 12 from process start, EventPipe CPU sampling");
        await Assert.That(printed).Contains($"machine: local {ExecutionHosts.DetectRid()}, NNUE kernel Vector128Kernel");
        await Assert.That(printed).Contains("Top 25 Methods");
        await Assert.That(printed[^1]).IsEqualTo($"trace: {expectedTrace}");
        await Assert.That(File.Exists(expectedTrace)).IsTrue();
        await Assert.That(File.Exists(expectedTrace + ".partial")).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(expectedTrace)).IsEqualTo("nettrace-bytes");
        await Assert.That(reportCall!.ArgumentList.SequenceEqual(
            ["tool", "exec", SpeedRunner.DotnetTrace, "--yes", "--", "report", expectedTrace, "topN", "-n", "25"])).IsTrue();
        await Assert.That(Directory.Exists(scratchEngineDir)).IsFalse();
    }

    [Test]
    public async Task LocalCompareMarksDirtyOnlyWhenEngineInputsHaveUncommittedChanges()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        RunnerFixture.Write(fixture.Candidate, "README.md", "dirty non-engine file");
        var linesCleanEngine = await RunLocalCompareAsync(fixture);
        RunnerFixture.Write(fixture.Candidate, "src/Veloce/engine.txt", "dirty engine file");
        var linesDirtyEngine = await RunLocalCompareAsync(fixture);

        await Assert.That(linesCleanEngine[1]).IsEqualTo($"  candidate:   {fixture.CandidateCommit}");
        await Assert.That(linesDirtyEngine[1]).IsEqualTo($"  candidate:   {fixture.CandidateCommit} + uncommitted worktree files");
    }

    [Test]
    public async Task CompareStopsAtFirstNodeMismatchAndReportsBothKernelsIncludingNotReported()
    {
        var starts = 0;
        var machine = new FakeBenchMachine(
            name: "local osx-arm64",
            label: "local",
            start: (side, args, _) =>
            {
                starts++;
                if (args.SequenceEqual(BenchProcedures.KernelProbeArguments))
                    return side == EngineSide.Candidate
                        ? new FakeEngine(output: ["NNUE kernel: Vector128Kernel", "Bench: 100 nodes 1000 nps"])
                        : new FakeEngine(output: ["Bench: 100 nodes 1000 nps"]);

                return side == EngineSide.Candidate
                    ? FakeEngine.Uci(500_000, 1_000_000, 1_100_000, 1_200_000)
                    : FakeEngine.Uci(500_001, 1_000_000, 1_100_000, 1_200_000);
            },
            load: () => new MachineLoad(0.5, 8));
        var lines = new List<RunLine>();

        var judgement = await SpeedRunner.CompareAsync(machine, new SpeedRequest.Compare(new SpeedWorkload.Bench(), 3, new Target.Local()),
            [], lines.Add, default);

        var printed = lines.Select(line => line.Text).ToList();
        await Assert.That(judgement).IsNull();
        await Assert.That(starts).IsEqualTo(4);
        await Assert.That(printed[0]).IsEqualTo("machine: local osx-arm64, NNUE kernel Vector128Kernel (candidate), not reported (baseline)");
        await Assert.That(printed).Contains("run 1 candidate: 500000 nodes 1200000 nps");
        await Assert.That(printed).Contains("run 1 baseline: 500001 nodes 1200000 nps");
        await Assert.That(printed[^1]).IsEqualTo("bench changed: nps comparison is not valid, run SPRT");
        await Assert.That(printed.Any(line => line.StartsWith("median ratio:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task CompareWarnsWhenLoadReachesAQuarterOfLogicalCores()
    {
        var loadCalls = 0;
        var machine = new FakeBenchMachine(
            name: "local osx-arm64",
            label: "local",
            start: (_, args, _) => args.SequenceEqual(BenchProcedures.KernelProbeArguments)
                ? new FakeEngine(output: ["NNUE kernel: Vector128Kernel", "Bench: 100 nodes 1000 nps"])
                : FakeEngine.Uci(500_000, 1_000_000, 1_000_000, 1_000_000),
            load: () => ++loadCalls == 1 ? new MachineLoad(0.5, 8) : new MachineLoad(3.0, 8));
        var lines = new List<RunLine>();

        var judgement = await SpeedRunner.CompareAsync(machine, new SpeedRequest.Compare(new SpeedWorkload.Bench(), 1, new Target.Local()),
            [], lines.Add, default);

        var printed = lines.Select(line => line.Text).ToList();
        await Assert.That(judgement).IsNotNull();
        await Assert.That(printed).Contains("nodes: 500000 on every run");
        await Assert.That(printed[^1]).StartsWith("warning: other load reached a quarter of the 8 logical cores");
    }

    [Test]
    public async Task ThreadedComparePrintsPreambleAndIgnoresNodeDifferences()
    {
        ImmutableArray<string> fens = ["8/8/8/8/8/8/8/4K2k w - - 0 1"];
        var machine = new FakeBenchMachine(
            name: "local osx-arm64",
            label: "local",
            start: (side, args, _) =>
            {
                if (args.SequenceEqual(BenchProcedures.KernelProbeArguments))
                    return new FakeEngine(output: ["NNUE kernel: Vector128Kernel", "Bench: 100 nodes 1000 nps"]);

                var nodes = side == EngineSide.Candidate ? 320_000 : 300_000;
                return new FakeEngine(line => line switch
                {
                    "uci" => ["uciok"],
                    "isready" => ["readyok"],
                    "go movetime 300" => [$"info depth 8 nodes {nodes} time 300", "bestmove e1e2"],
                    _ => []
                });
            },
            load: () => new MachineLoad(0.25, 8));
        var lines = new List<RunLine>();

        var judgement = await SpeedRunner.CompareAsync(machine, new SpeedRequest.Compare(new SpeedWorkload.Threaded(4), 2, new Target.Local()),
            fens, lines.Add, default);

        var printed = lines.Select(line => line.Text).ToList();
        await Assert.That(judgement!.Verdict is SpeedVerdict.Speedup).IsTrue();
        await Assert.That(printed).Contains("4 threads, Hash 16, 1 bench positions at movetime 300. Nodes vary between runs, so only nps is compared.");
        await Assert.That(printed.Any(line => line.StartsWith("nodes:", StringComparison.Ordinal))).IsFalse();
        await Assert.That(printed.Any(line => line.StartsWith("warning:", StringComparison.Ordinal))).IsFalse();
    }

    private static async Task<List<string>> RunLocalCompareAsync(LinkedGitFixture fixture)
    {
        var realGit = new ChildProcesses();
        var commands = new FakeProcesses
        {
            Capture = (start, ct, input) =>
            {
                if (start.FileName == "/usr/sbin/sysctl")
                    return Task.FromResult(new CapturedChild(RunnerFixture.Success,
                        start.ArgumentList.Contains("vm.loadavg") ? "{ 0.50 0.40 0.30 }\n" : "8\n", ""));
                if (start.ArgumentList.Contains("--show-toplevel"))
                {
                    start.WorkingDirectory = fixture.Candidate;
                    start.ArgumentList[1] = fixture.Candidate;
                }

                return realGit.CaptureAsync(start, ct, input);
            },
            Stream = (start, _, _) =>
            {
                var output = start.ArgumentList[start.ArgumentList.IndexOf("--output") + 1];
                RunnerFixture.Write(output, EngineSources.ExecutableName("Veloce.Uci", ExecutionHosts.DetectRid()), "apphost");
                return Task.FromResult(RunnerFixture.Success);
            },
            Conversation = start => start.ArgumentList.SequenceEqual(BenchProcedures.KernelProbeArguments)
                ? new FakeEngine(output: ["NNUE kernel: Vector128Kernel", "Bench: 100 nodes 1000 nps"])
                : FakeEngine.Uci(500_000, 1_000_000, 1_000_000, 1_000_000)
        };
        var lines = new List<RunLine>();
        await CreateRunner(commands, new FixedClock(FixedNow))
            .RunAsync(new SpeedRequest.Compare(new SpeedWorkload.Bench(), 1, new Target.Local()), lines.Add, default);
        return lines.Select(line => line.Text).ToList();
    }

    private static SpeedRunner CreateRunner(IChildProcesses commands, TimeProvider clock) => new(
        new EngineSources(commands),
        new ExecutionHosts(commands, new TournamentWorker(commands), new UnusedRemoteProvider(),
            new OpeningBookStore(new HttpClient(), clock, OpeningBooks.All)),
        commands, clock);

    private sealed class FakeBenchMachine(string name, string label,
        Func<EngineSide, ImmutableArray<string>, IReadOnlyDictionary<string, string>?, IChildConversation> start,
        Func<MachineLoad?>? load = null) : IBenchMachine
    {
        public string Name => name;
        public string Label => label;

        public IChildConversation Start(EngineSide side, ImmutableArray<string> arguments, IReadOnlyDictionary<string, string>? environment = null) =>
            start(side, arguments, environment);

        public Task<MachineLoad?> ReadLoadAsync(CancellationToken ct) => Task.FromResult(load?.Invoke());

        public string WorkPath(string fileName) => fileName;

        public Task FetchAsync(string workPath, string destination, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class UnusedRemoteProvider : IRemoteProvider
    {
        public RemoteSpec ParseTarget(RemoteTargetOptions options) => throw new NotSupportedException();
        public IExecutionHost Resolve(RemoteSpec spec, Repository repo, OpeningBook book) => throw new NotSupportedException();
        public Task<string> BuildImageAsync(Repository repo, SshCidr? sshCidr, Action<RunLine> onLine, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RemoteResource>> StatusAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RemoteResource>> CleanupAsync(RemoteCleanup scope, bool dryRun, CancellationToken ct) => throw new NotSupportedException();
    }
}
