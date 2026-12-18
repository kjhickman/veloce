using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Providers.Aws;
using Veloce.Runner.Remote;
using Veloce.Runner.Spsa;
using Veloce.Runner.UnitTests.Workspace;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Spsa;

public partial class SpsaRunnerTests
{
    private static readonly DateTimeOffset Now = SpsaFixture.PlannedAt;
    private static readonly string LocalRid = ExecutionHosts.DetectRid();

    [Test]
    public async Task ARemoteTuneValidatesBeforeLeasingThenStagesChecksAndPlaysToItsCap()
    {
        using var sandbox = new RunnerFixture();
        var tune = await RemoteTune.CreateAsync(sandbox);

        var stop = await tune.StartAsync(games: 16, starts: [new("Tune_ReverseFutilityMargin", 300)]);

        var folder = tune.Folder();
        var plan = folder.ReadPlan()!;
        var session = folder.ReadSession()!;
        var status = SpsaStatus.Read(folder).Render(Now);
        string[] remotePublish = LocalRid == RemoteLayout.EngineRid ? [] : ["publish linux-x64"];
        await Assert.That(stop).IsEqualTo(SpsaStop.ReachedCap);
        await Assert.That(tune.Events.SequenceEqual([
            "resolve UHO_Lichess_4852_v1.epd", $"publish {LocalRid}", "uci local", .. remotePublish, "lease-start", "upload", "extract",
            "stop-watchdog", "book", "compliance", "uci remote", "batch 0", "batch 1", "batch 2", "batch 3", "lease-release"
        ])).IsTrue();
        await Assert.That(plan.Parameters.SequenceEqual([SpsaFixture.Margin with { Start = 300 }, SpsaFixture.Depth])).IsTrue();
        await Assert.That((plan.Seed, plan.Dirty, plan.Source.Commit, plan.Gains.ScheduledPairs, plan.BatchPairs))
            .IsEqualTo((7UL, false, tune.Git.CandidateCommit, 8L, 2));
        await Assert.That(File.ReadAllText(Path.Combine(folder.SourceRoot, "src", "Veloce", "engine.txt"))).IsEqualTo("candidate");
        await Assert.That(session with { Runner = null!, StartedAt = default, End = null }).IsEqualTo(new SpsaSession(1, null!, default,
            new LaunchTarget("aws:us-east-2:c7a.16xlarge", 64, 18_000, tune.Spec.WorstCaseUsd), 4, false, 8, 0));
        await Assert.That(session.End!.Stop).IsEqualTo(SpsaStop.ReachedCap);
        await Assert.That(folder.ReadJournal()[^1].PairsApplied).IsEqualTo(8);
        await Assert.That(tune.BatchCommands.All(command => command.Contains("'-concurrency' '4'", StringComparison.Ordinal)
            && command.Contains("'option.Tune_QuietMovePruningMaxDepth=", StringComparison.Ordinal))).IsTrue();
        await Assert.That(tune.Lines).Contains($"Launch plan: spsa {folder.Id}");
        await Assert.That(tune.Lines).Contains("  lease limit: 5h 00m (worst-case cost $" + tune.Spec.WorstCaseUsd.ToString("0.00", CultureInfo.InvariantCulture) + ")");
        await Assert.That(tune.Lines).Contains("  concurrency: 4, 1 batch in flight on 4 game slots");
        await Assert.That(tune.Lines).Contains("SPSA finished: 16 of 16 games. Tuned values:");
        await Assert.That(status[0]).IsEqualTo($"spsa {folder.Id}: finished: the tune reached its game cap");
        await Assert.That(status.Any(line => line.StartsWith("  warning:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ResumingRebuildsFromTheSavedSourceAndContinuesTheBatchIndicesUnderANewCap()
    {
        using var sandbox = new RunnerFixture();
        var tune = await RemoteTune.CreateAsync(sandbox);
        await tune.StartAsync(games: 8);
        var id = tune.Folder().Id;
        var published = new List<string>();
        tune.Events.Clear();
        tune.OnPublish = published.Add;

        await Assert.That(async () => await tune.ResumeAsync(id, games: null)).Throws<UsageException>()
            .WithMessageContaining("has played 8 games, so a cap of 8 leaves nothing to play");
        var stop = await tune.ResumeAsync(id, games: 16);

        var folder = tune.Folder();
        await Assert.That(stop).IsEqualTo(SpsaStop.ReachedCap);
        await Assert.That(tune.Events.SequenceEqual([
            "resolve UHO_Lichess_4852_v1.epd", "publish linux-x64", "lease-start", "upload", "extract", "stop-watchdog", "book",
            "compliance", "uci remote", "batch 2", "batch 3", "lease-release"
        ])).IsTrue();
        await Assert.That(published.Single()).IsEqualTo(folder.SourceRoot);
        await Assert.That((folder.ReadSession()!.Number, folder.ReadSession()!.PairCap)).IsEqualTo((2, 8L));
        await Assert.That(folder.ReadJournal().Where(entry => entry.Batch is not null).Select(entry => (entry.Session, entry.Batch!.Index, entry.Batch.K))
            .SequenceEqual([(1, 0L, 1L), (1, 1L, 3L), (2, 2L, 5L), (2, 3L, 7L)])).IsTrue();
        await Assert.That(tune.Lines).Contains("  session:     2, from 8 of 16 games");
    }

    [Test]
    [Arguments(false, "Tune_Missing", "The tuning build declares no Tune_Missing.")]
    [Arguments(true, null, "The engine declares no Tune_ options, so it is not a tuning build.")]
    public async Task ASelectionTheBuildCannotServeFailsBeforeAnythingIsLeasedOrSaved(bool standardBuild, string? only, string message)
    {
        using var sandbox = new RunnerFixture();
        var tune = await RemoteTune.CreateAsync(sandbox);
        if (standardBuild)
            tune.UciReply = ["id name Veloce 1.2.3", "option name Hash type spin default 16 min 1 max 16384", "uciok"];

        Exception? failure = null;
        try
        {
            await tune.StartAsync(games: 16, only: only is null ? [] : [only]);
        }
        catch (Exception ex) when (ex is UsageException or RunnerException)
        {
            failure = ex;
        }

        await Assert.That(failure?.Message).StartsWith(message);
        await Assert.That(failure is UsageException).IsEqualTo(!standardBuild);
        await Assert.That(tune.Events.SequenceEqual(["resolve UHO_Lichess_4852_v1.epd", $"publish {LocalRid}", "uci local"])).IsTrue();
        await Assert.That(Directory.Exists(Path.Combine(tune.Git.Main, "artifacts", "results", "spsa"))).IsFalse();
    }

    [Test]
    public async Task AFailureOnTheMachineEndsTheSessionAsFailedReleasesTheLeaseAndStaysResumable()
    {
        using var sandbox = new RunnerFixture();
        var tune = await RemoteTune.CreateAsync(sandbox);
        tune.Compliance = new ChildExit(1, null, false);

        var stop = await tune.StartAsync(games: 16);

        var folder = tune.Folder();
        var status = SpsaStatus.Read(folder).Render(Now);
        await Assert.That(stop).IsEqualTo(SpsaStop.Failed);
        await Assert.That(tune.Events[^2..].SequenceEqual(["compliance", "lease-release"])).IsTrue();
        await Assert.That(folder.ReadSession()!.End).IsEqualTo(new SpsaSessionEnd(Now, SpsaStop.Failed,
            "fastchess --compliance failed for the tuning build (exit 1)."));
        await Assert.That(folder.ReadJournal().IsEmpty).IsTrue();
        await Assert.That(tune.Errors.SequenceEqual([
            "SPSA failed: fastchess --compliance failed for the tuning build (exit 1).", $"Continue with: just spsa resume {folder.Id} --remote"
        ])).IsTrue();
        await Assert.That(status[0]).IsEqualTo($"spsa {folder.Id}: failed: fastchess --compliance failed for the tuning build (exit 1).");
        await Assert.That(status).Contains($"  resume:   just spsa resume {folder.Id} --remote");
    }

    [Test]
    public async Task AnInterruptKeepsWhatWasAppliedEndsTheSessionAsCanceledAndPrintsHowToContinue()
    {
        using var sandbox = new RunnerFixture();
        var tune = await RemoteTune.CreateAsync(sandbox);
        tune.InterruptAtBatch = 1;

        var stop = await tune.StartAsync(games: 16);

        var folder = tune.Folder();
        await Assert.That(stop).IsEqualTo(SpsaStop.Canceled);
        await Assert.That(tune.Events[^3..].SequenceEqual(["batch 0", "batch 1", "lease-release"])).IsTrue();
        await Assert.That(folder.ReadSession()!.End!.Stop).IsEqualTo(SpsaStop.Canceled);
        await Assert.That(SpsaProgress.From(folder.ReadPlan()!, folder.ReadJournal()) with { Theta = default, TotalScore = BatchScore.Zero })
            .IsEqualTo(new SpsaProgress(default, 2, 2, BatchScore.Zero));
        await Assert.That(tune.Lines[^1]).IsEqualTo(
            $"SPSA stopped: canceled after 4 of 16 games. Continue with: just spsa resume {folder.Id} --remote");
    }

    private sealed partial class RemoteTune : IRemoteProvider, IMachineLease
    {
        private readonly RunnerFixture sandbox;
        private readonly FakeProcesses processes;
        private readonly CancellationTokenSource interrupt = new();

        private RemoteTune(RunnerFixture sandbox, LinkedGitFixture git)
        {
            this.sandbox = sandbox;
            Git = git;
            var realGit = new ChildProcesses();
            processes = new FakeProcesses
            {
                Capture = (start, ct, input) => start.FileName switch
                {
                    "git" => realGit.CaptureAsync(InCandidateWorktree(start), ct, input),
                    "scp" => Completed("upload"),
                    "ssh" => Task.FromResult(RunRemote(start.ArgumentList[^1])),
                    _ => throw new InvalidOperationException($"Unexpected capture: {start.FileName}")
                },
                Stream = (start, onLine, _) =>
                {
                    if (start.FileName == "ssh")
                    {
                        Events.Add("compliance");
                        onLine(new RunLine("Engine passed all compliance checks.", false));
                        return Task.FromResult(Compliance);
                    }

                    var rid = start.ArgumentList[start.ArgumentList.IndexOf("--runtime") + 1];
                    Events.Add($"publish {rid}{(start.ArgumentList.Contains("-p:VeloceTune=true") ? "" : " as a standard build")}");
                    OnPublish?.Invoke(start.WorkingDirectory);
                    RunnerFixture.Write(start.ArgumentList[start.ArgumentList.IndexOf("--output") + 1],
                        EngineSources.ExecutableName("Veloce.Uci", rid), "apphost");
                    return Task.FromResult(RunnerFixture.Success);
                },
                Conversation = start =>
                {
                    Events.Add(start.FileName == "ssh" ? "uci remote" : "uci local");
                    return new FakeEngine(line => line == "uci" ? UciReply : []);
                }
            };
        }

        public LinkedGitFixture Git { get; }
        public AwsSpec Spec { get; } = new(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.SpsaDefault, null);
        public List<string> Events { get; } = [];
        public List<string> Lines { get; } = [];
        public List<string> Errors { get; } = [];
        public List<string> BatchCommands { get; } = [];
        public Action<string>? OnPublish { get; set; }
        public ChildExit Compliance { get; set; } = RunnerFixture.Success;
        public long? InterruptAtBatch { get; set; }
        public IEnumerable<string> UciReply { get; set; } =
        [
            "id name Veloce 0.0.0-tune", "option name Hash type spin default 16 min 1 max 16384",
            "option name Tune_ReverseFutilityMargin type spin default 80 min 30 max 330",
            "option name Tune_QuietMovePruningMaxDepth type spin default 3 min 1 max 6", "uciok"
        ];
        public ExecutionProfile Profile { get; } = new(RemoteLayout.EngineRid, 64, "aws:us-east-2:c7a.16xlarge", "ami-0123456789abcdef0");

        public static async Task<RemoteTune> CreateAsync(RunnerFixture sandbox) =>
            new(sandbox, await LinkedGitFixture.CreateAsync(sandbox.Root, createBaseline: false));

        public Task<SpsaStop> StartAsync(int games, string[]? only = null, KeyValuePair<string, int>[]? starts = null) =>
            RunAsync(new SpsaRequest.Start(new Target.Remote(Spec), 4, SourcePolicy.Clean, games, batchPairs: 2, 0.002, seed: 7, [.. only ?? []],
                [.. starts ?? []], TimeControl.Parse("5+0.05"), 16, OpeningBooks.UhoLichess.Book));

        public Task<SpsaStop> ResumeAsync(RunId id, int? games) => RunAsync(new SpsaRequest.Resume(new Target.Remote(Spec), 4, id, games));

        public SpsaRunFolder Folder()
        {
            var folder = Directory.EnumerateDirectories(Path.Combine(Git.Main, "artifacts", "results", "spsa")).Single();
            return SpsaRunFolder.At(folder, RunId.Parse(Path.GetFileName(folder)));
        }

        public RemoteSpec ParseTarget(RemoteTargetOptions options) => throw new NotSupportedException();
        public IExecutionHost Resolve(RemoteSpec spec, Repository repo, OpeningBook book) => throw new NotSupportedException();
        public Task<string> BuildImageAsync(Repository repo, SshCidr? sshCidr, Action<RunLine> onLine, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RemoteResource>> StatusAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<RemoteResource>> CleanupAsync(RemoteCleanup scope, bool dryRun, CancellationToken ct) => throw new NotSupportedException();

        public IMachineLease ResolveMachine(RemoteSpec spec, Repository repo, OpeningBook? book = null)
        {
            Events.Add($"resolve {book?.File}");
            return this;
        }

        public async Task<T> WithMachineAsync<T>(RunId id, Func<RemoteMachine, CancellationToken, Task<T>> body, Action<RunLine> onLine,
            CancellationToken ct)
        {
            Events.Add("lease-start");
            onLine(new RunLine("Leased i-0123456789abcdef0 (c7a.16xlarge, us-east-2a).", false));
            try
            {
                return await body(new RemoteMachine(
                    new SshEndpoint("198.51.100.20", Path.Combine(sandbox.Root, "client"), Path.Combine(sandbox.Root, "known_hosts")),
                    Now.AddHours(5), "c7a.16xlarge", "i-0123456789abcdef0 (us-east-2a)"), ct);
            }
            finally
            {
                Events.Add("lease-release");
                onLine(new RunLine("Terminated i-0123456789abcdef0.", false));
            }
        }

        private async Task<SpsaStop> RunAsync(SpsaRequest request)
        {
            var clock = new FixedClock(Now);
            var runner = new SpsaRunner(new EngineSources(processes),
                new ExecutionHosts(processes, new TournamentWorker(processes), this, new OpeningBookStore(new HttpClient(), clock, OpeningBooks.All)),
                this, new OpeningBookStore(new HttpClient(), clock, OpeningBooks.All), processes, clock);
            return await runner.RunAsync(request, line => (line.IsError ? Errors : Lines).Add(line.Text), interrupt.Token);
        }

        private ProcessStartInfo InCandidateWorktree(ProcessStartInfo start)
        {
            if (start.ArgumentList.Contains("--show-toplevel"))
            {
                start.WorkingDirectory = Git.Candidate;
                start.ArgumentList[1] = Git.Candidate;
            }

            return start;
        }

        private Task<CapturedChild> Completed(string name)
        {
            Events.Add(name);
            return Task.FromResult(new CapturedChild(RunnerFixture.Success, "", ""));
        }

        private CapturedChild RunRemote(string command)
        {
            if (BatchDirectory().Match(command) is { Success: true } batch)
            {
                var index = long.Parse(batch.Groups[1].Value, CultureInfo.InvariantCulture);
                Events.Add($"batch {index}");
                BatchCommands.Add(command);
                if (index == InterruptAtBatch)
                {
                    interrupt.Cancel();
                    return new CapturedChild(new ChildExit(null, "SIGINT", true), "", "");
                }

                var played = SpsaFixture.Played(wins: 2, losses: 1, draws: 1);
                return new CapturedChild(played.Exit, $"{played.StandardOutput}\n{SshSpsaMachine.PgnMarker}\n{played.Pgn}", "");
            }

            if (command.StartsWith("exec 'sha256sum'", StringComparison.Ordinal))
            {
                Events.Add("book");
                return new CapturedChild(RunnerFixture.Success, $"{OpeningBooks.UhoLichess.Book.Sha256}  book\n", "");
            }

            Events.Add(command == RemoteLayout.StopStageWatchdog ? "stop-watchdog" : "extract");
            return new CapturedChild(RunnerFixture.Success, "", "");
        }

        [GeneratedRegex(@"\Amkdir -p '/work/[^']+/batches/(\d+)'")]
        private static partial Regex BatchDirectory();
    }
}
