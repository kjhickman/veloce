using System.Collections.Immutable;
using System.Diagnostics;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Providers.Aws;
using Veloce.Runner.Remote;
using Veloce.Runner.Speed;
using Veloce.Runner.UnitTests.Providers.Aws;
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

    [Test]
    public async Task RemoteSpeedRunFailsBeforePublishingOrLeasingWhenNoImageIsPinned()
    {
        using var sandbox = new RunnerFixture();
        using var aws = new AwsFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var realGit = new ChildProcesses();
        var publishes = 0;
        var commands = new FakeProcesses
        {
            Capture = (start, ct, input) =>
            {
                if (start.ArgumentList.Contains("--show-toplevel"))
                {
                    start.WorkingDirectory = fixture.Candidate;
                    start.ArgumentList[1] = fixture.Candidate;
                }

                return realGit.CaptureAsync(start, ct, input);
            },
            Stream = (_, _, _) =>
            {
                publishes++;
                return Task.FromResult(RunnerFixture.Success);
            }
        };
        var spec = aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, null, null, RemoteWorkload.Speed));
        var lines = new List<RunLine>();

        await Assert.That(async () => await CreateRunner(commands, new FixedClock(FixedNow), aws.Provider)
            .RunAsync(new SpeedRequest.Compare(new SpeedWorkload.Bench(), 3, new Target.Remote(spec)), lines.Add, default))
            .Throws<UsageException>();

        await Assert.That(publishes).IsEqualTo(0);
        await Assert.That(lines.Count).IsEqualTo(0);
        await Assert.That(aws.Calls.Count).IsEqualTo(0);
        await Assert.That(aws.HttpRequests).IsEqualTo(0);
    }

    [Test]
    public async Task RemoteProfilePrintsPlanBeforePublishAndLeaseFetchesBeforeReleaseAndReportsAfterRelease()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var clock = new FixedClock(FixedNow);
        var events = new List<string>();
        var lines = new List<RunLine>();
        var realGit = new ChildProcesses();
        var ssh = new SshEndpoint("198.51.100.20", Path.Combine(sandbox.Root, "client"), Path.Combine(sandbox.Root, "known_hosts"));
        var remoteMachine = new RemoteMachine(ssh, FixedNow.AddMinutes(27), "c7a.16xlarge", "i-0123456789abcdef0 (us-east-2a)");
        RunId? leasedRunId = null;
        string? publishedRid = null;
        var commands = new FakeProcesses
        {
            Capture = (start, ct, input) =>
            {
                if (start.FileName == "scp")
                {
                    if (start.ArgumentList[^1].StartsWith("ubuntu@", StringComparison.Ordinal))
                    {
                        events.Add("upload");
                        return Task.FromResult(new CapturedChild(RunnerFixture.Success, "", ""));
                    }

                    events.Add("fetch");
                    File.WriteAllText(start.ArgumentList[^1], "remote-nettrace");
                    return Task.FromResult(new CapturedChild(RunnerFixture.Success, "", ""));
                }

                if (start.FileName == "ssh")
                {
                    var cmd = start.ArgumentList[^1];
                    events.Add(cmd == RemoteLayout.StopStageWatchdog ? "stop-watchdog" : "extract");
                    return Task.FromResult(new CapturedChild(RunnerFixture.Success, "", ""));
                }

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
                    publishedRid = start.ArgumentList[start.ArgumentList.IndexOf("--runtime") + 1];
                    RunnerFixture.Write(start.ArgumentList[start.ArgumentList.IndexOf("--output") + 1], "Veloce.Uci", "linux-apphost");
                    return Task.FromResult(RunnerFixture.Success);
                }

                if (start.FileName == "dotnet" && start.ArgumentList[0] == "tool")
                {
                    events.Add("report");
                    onLine(new RunLine("Top 25 Remote Methods", false));
                    return Task.FromResult(RunnerFixture.Success);
                }

                throw new InvalidOperationException($"Unexpected stream: {start.FileName}");
            },
            Conversation = _ =>
            {
                events.Add("profile");
                return new FakeEngine(output: ["NNUE kernel: Vector512Kernel", "Bench: 323850 nodes 2500000 nps"]);
            }
        };
        var provider = new RecordingRemoteProvider(
            new ExecutionProfile("linux-x64", 64, "aws:us-east-2:c7a.16xlarge", "ami-0123456789abcdef0"),
            async (id, body, ct) =>
            {
                leasedRunId = id;
                events.Add("lease-start");
                try
                {
                    return await body(remoteMachine, ct);
                }
                finally
                {
                    events.Add("lease-release");
                }
            });
        var spec = new AwsSpec(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.SpeedDefault, null);

        await CreateRunner(commands, clock, provider).RunAsync(new SpeedRequest.Profile(12, new Target.Remote(spec)), line =>
        {
            if (line.Text.StartsWith("Launch plan:", StringComparison.Ordinal))
                events.Add("plan");
            lines.Add(line);
        }, default);

        var printed = lines.Select(line => line.Text).ToList();
        var expectedTrace = Path.Combine(fixture.Candidate, "artifacts", "profiles",
            $"{clock.GetLocalNow():yyyyMMdd-HHmmss}-c7a.16xlarge-Vector512Kernel.nettrace");
        await Assert.That(events.SequenceEqual([
            "plan", "publish", "lease-start", "upload", "extract", "stop-watchdog", "profile", "fetch", "lease-release", "report"
        ])).IsTrue();
        await Assert.That(publishedRid).IsEqualTo("linux-x64");
        await Assert.That(printed[0]).IsEqualTo($"Launch plan: profile {leasedRunId}");
        await Assert.That(printed).Contains("  target:      remote aws:us-east-2:c7a.16xlarge, 64 cores");
        await Assert.That(printed).Contains("  lease limit: 30m 00s (worst-case cost $1.64)");
        await Assert.That(printed).Contains("machine: c7a.16xlarge i-0123456789abcdef0 (us-east-2a), NNUE kernel Vector512Kernel");
        await Assert.That(printed.Any(line => line.Contains("different runner inputs", StringComparison.Ordinal))).IsFalse();
        await Assert.That(printed[^1]).IsEqualTo($"trace: {expectedTrace}");
        await Assert.That(await File.ReadAllTextAsync(expectedTrace)).IsEqualTo("remote-nettrace");
    }

    private static SpeedRunner CreateRunner(IChildProcesses commands, TimeProvider clock, IRemoteProvider? remote = null)
    {
        var provider = remote ?? new UnusedRemoteProvider();
        return new(
            new EngineSources(commands),
            new ExecutionHosts(commands, new TournamentWorker(commands), provider,
                new OpeningBookStore(new HttpClient(), clock, OpeningBooks.All)),
            provider, commands, clock);
    }

    private sealed class RecordingRemoteProvider(ExecutionProfile profile,
        Func<RunId, Func<RemoteMachine, CancellationToken, Task<string?>>, CancellationToken, Task<string?>> withMachine)
        : IRemoteProvider, IMachineLease
    {
        public ExecutionProfile Profile => profile;
        public RemoteSpec ParseTarget(RemoteTargetOptions options) => throw new NotSupportedException();
        public IExecutionHost Resolve(RemoteSpec spec, Repository repo, OpeningBook book) => throw new NotSupportedException();
        public IMachineLease ResolveMachine(RemoteSpec spec, Repository repo, OpeningBook? book = null) => this;
        public Task<string> BuildImageAsync(Repository repo, SshCidr? sshCidr, Action<RunLine> onLine, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RemoteResource>> StatusAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RemoteResource>> CleanupAsync(RemoteCleanup scope, bool dryRun, CancellationToken ct) => throw new NotSupportedException();

        public async Task<T> WithMachineAsync<T>(RunId id, Func<RemoteMachine, CancellationToken, Task<T>> body, Action<RunLine> onLine,
            CancellationToken ct)
        {
            T result = default!;
            await withMachine(id, async (machine, leaseCt) =>
            {
                result = await body(machine, leaseCt);
                return null;
            }, ct);
            return result;
        }
    }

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
        public IMachineLease ResolveMachine(RemoteSpec spec, Repository repo, OpeningBook? book = null) => throw new NotSupportedException();
        public Task<string> BuildImageAsync(Repository repo, SshCidr? sshCidr, Action<RunLine> onLine, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RemoteResource>> StatusAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RemoteResource>> CleanupAsync(RemoteCleanup scope, bool dryRun, CancellationToken ct) => throw new NotSupportedException();
    }
}
