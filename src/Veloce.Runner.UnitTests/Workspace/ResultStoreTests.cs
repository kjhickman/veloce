using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Workspace;

public class ResultStoreTests
{
    [Test]
    [Arguments("sprt_h0", "H0")]
    [Arguments("sprt_h1", "H1")]
    public async Task ReusesOnlyExactDecisionsAndPrintsTheLastFourSummaries(string reason, string decision)
    {
        using var sandbox = new RunnerFixture();
        var (repo, store, id, key, plan, run) = BeginSprt(sandbox);
        await using var disposable = run;
        var evidence = await WriteEvidenceAsync(run.Files, id, plan, reason,
            "Elo: old\nElo: 6\nGames: 20\nPtnml(0-2): 1 1 3 2 3\nLLR: 3\nhuman text\n");

        var fresh = await run.FinalizeAsync(evidence, default);
        var hit = await store.FindReusableAsync(repo, key, default);

        await Assert.That(fresh).IsEqualTo(new RunOutcome.Decided(run.Files.Root, Enum.Parse<SprtDecision>(decision), Reused: false));
        await Assert.That(hit!.Outcome).IsEqualTo(new RunOutcome.Decided(run.Files.Root, Enum.Parse<SprtDecision>(decision), Reused: true));
        await Assert.That(hit.SummaryLines.SequenceEqual(["Elo: 6", "Games: 20", "Ptnml(0-2): 1 1 3 2 3", "LLR: 3"])).IsTrue();
        await Assert.That(hit.DecisionLine).IsEqualTo($"SPRT result: {decision} accepted");
        await Assert.That(File.ReadLines(run.Files.RunLog).First()).IsEqualTo($"Launch plan: sprt {id}");
        await Assert.That(File.ReadLines(run.Files.RunLog).Last()).IsEqualTo(hit.DecisionLine);
        await Assert.That(File.Exists(run.Files.RunLog + ".partial")).IsFalse();

        var changed = new[]
        {
            new ReuseKey(key.CandidateTree, key.BaselineTree, key.Bounds, RunnerFixture.Schedule(10), key.Book, key.Target, key.Runtime),
            new ReuseKey(key.CandidateTree, key.BaselineTree, key.Bounds, key.Schedule, key.Book, "aws:us-east-2:c7a.16xlarge", key.Runtime),
            new ReuseKey(key.CandidateTree, key.BaselineTree, key.Bounds, key.Schedule, RunnerFixture.Book(new string('b', 64)), key.Target, key.Runtime),
            new ReuseKey(key.CandidateTree, key.BaselineTree, key.Bounds, key.Schedule, new OpeningBook.Pgn(key.Book.File, key.Book.Sha256, 8), key.Target, key.Runtime),
            new ReuseKey(key.CandidateTree, key.BaselineTree, key.Bounds, key.Schedule, key.Book, key.Target, "osx-arm64:other"),
            new ReuseKey(key.CandidateTree, key.BaselineTree, SprtBounds.Create(SprtMode.Gain, 0, 5), key.Schedule, key.Book, key.Target, key.Runtime)
        };
        foreach (var other in changed)
            await Assert.That(await store.FindReusableAsync(repo, other, default)).IsNull();
    }

    [Test]
    public async Task WorktreeRunsLandInTheMainCheckoutAndAreReusableFromAnyCheckout()
    {
        using var sandbox = new RunnerFixture();
        var main = Path.Combine(sandbox.Root, "main");
        var worktree = new Repository(Path.Combine(sandbox.Root, "worktree"), main);
        var (_, store, id, key, plan, run) = BeginSprt(worktree);
        await using var disposable = run;
        var evidence = await WriteEvidenceAsync(run.Files, id, plan, "sprt_h1");
        await run.FinalizeAsync(evidence, default);

        await Assert.That(run.Files.Root).IsEqualTo(Path.Combine(main, "artifacts", "results", "sprt", id.Value));
        await Assert.That(Directory.Exists(Path.Combine(worktree.Root, "artifacts"))).IsFalse();
        foreach (var other in new[] { new Repository(Path.Combine(sandbox.Root, "other worktree"), main), new Repository(main, main) })
            await Assert.That((await store.FindReusableAsync(other, key, default))!.Outcome)
                .IsEqualTo(new RunOutcome.Decided(run.Files.Root, SprtDecision.H1, Reused: true));
    }

    [Test]
    public async Task CompletedEventOverridesMisleadingHumanH1AndChildCannotSpoofMetadata()
    {
        using var sandbox = new RunnerFixture();
        var (repo, store, id, key, plan, run) = BeginSprt(sandbox);
        await using var disposable = run;
        run.Append(new RunLine($"a child line\n{key.Format()}\r\nSPRT result: H1 accepted", false));
        run.Append(new RunLine("SPRT result: H0 accepted", true));
        var evidence = await WriteEvidenceAsync(run.Files, id, plan, "completed", "SPRT: H1 was accepted\n");

        await Assert.That(await run.FinalizeAsync(evidence, default)).IsEqualTo(new RunOutcome.Inconclusive(run.Files.Root));
        var log = await File.ReadAllLinesAsync(run.Files.RunLog);
        await Assert.That(log.Count(line => line.StartsWith("Reuse key: ", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(log.Any(line => line.StartsWith("SPRT result:", StringComparison.Ordinal))).IsFalse();
        await Assert.That(log.Contains("[out] SPRT result: H1 accepted")).IsTrue();
        await Assert.That(log.Contains("[err] SPRT result: H0 accepted")).IsTrue();
        await Assert.That(await store.FindReusableAsync(repo, key, default)).IsNull();
    }

    [Test]
    [Arguments("games.pgn")]
    [Arguments("status.json")]
    [Arguments("foreign-artifact")]
    [Arguments("missing-digest")]
    [Arguments("wrong-exit")]
    [Arguments("wrong-marker")]
    [Arguments("partial-log")]
    [Arguments("wrong-concurrency")]
    public async Task ReuseRejectsTamperedOrUnfinalizedEvidence(string tamper)
    {
        using var sandbox = new RunnerFixture();
        var (repo, store, id, key, plan, run) = BeginSprt(sandbox);
        await using var disposable = run;
        var files = run.Files;
        var evidence = await WriteEvidenceAsync(files, id, plan, "sprt_h1");
        await run.FinalizeAsync(evidence, default);
        await Assert.That(await store.FindReusableAsync(repo, key, default)).IsNotNull();

        if (tamper == "games.pgn")
            File.WriteAllText(files.Pgn, File.ReadAllText(files.Pgn).Replace("1. e4", "1. d4", StringComparison.Ordinal));
        else if (tamper == "wrong-marker")
            File.WriteAllText(files.RunLog, File.ReadAllText(files.RunLog).Replace("H1 accepted", "H0 accepted", StringComparison.Ordinal));
        else if (tamper == "partial-log")
            File.Move(files.RunLog, files.RunLog + ".partial");
        else
        {
            var receipt = evidence.Receipt;
            if (tamper == "wrong-concurrency")
            {
                RunnerFixture.WriteMatch(files, "sprt_h1", concurrency: 1);
                receipt = receipt with { Artifacts = await ReceiptFile.HashArtifactsAsync(files, default) };
            }
            else
                receipt = tamper switch
                {
                    "status.json" => receipt with { RunId = "other" },
                    "foreign-artifact" => receipt with { Artifacts = receipt.Artifacts.Add(new("../other.pgn", 0, new string('a', 64))) },
                    "missing-digest" => receipt with { Artifacts = [.. receipt.Artifacts.Where(item => item.Name != "games.pgn")] },
                    _ => receipt with { Stages = receipt.Stages.SetItem(0, receipt.Stages[0] with { Exit = new(7, null, false) }) }
                };
            File.Delete(files.Status);
            await ReceiptFile.WriteAsync(files, receipt, default);
        }

        await Assert.That(await store.FindReusableAsync(repo, key, default)).IsNull();
    }

    [Test]
    public async Task ValidReceiptWithClampedConcurrencyDoesNotPublishADecision()
    {
        using var sandbox = new RunnerFixture();
        var (repo, store, id, key, plan, run) = BeginSprt(sandbox);
        await using var disposable = run;
        var evidence = await WriteEvidenceAsync(run.Files, id, plan, "sprt_h1", concurrency: 1);

        var result = (RunOutcome.Failed)await run.FinalizeAsync(evidence, default);
        await Assert.That(result.Diagnostic).Contains("concurrency 1, but the plan requested 2");
        await Assert.That(await store.FindReusableAsync(repo, key, default)).IsNull();
    }

    [Test]
    [Arguments("time forfeit", "")]
    [Arguments("normal", "Warning; Illegal PV move baseline: e2e5")]
    public async Task InvalidPgnOrLogFinalizesFailureWithoutDecision(string termination, string rawLog)
    {
        using var sandbox = new RunnerFixture();
        var (repo, store, id, key, plan, run) = BeginSprt(sandbox);
        await using var disposable = run;
        var evidence = await WriteEvidenceAsync(run.Files, id, plan, "sprt_h1", rawLog, termination);

        await Assert.That(await run.FinalizeAsync(evidence, default) is RunOutcome.Failed).IsTrue();
        var log = await File.ReadAllTextAsync(run.Files.RunLog);
        await Assert.That(log).Contains("[runner] SPRT failed:");
        await Assert.That(log.Contains("SPRT result:", StringComparison.Ordinal)).IsFalse();
        await Assert.That(await store.FindReusableAsync(repo, key, default)).IsNull();
    }

    [Test]
    [Arguments("normal")]
    [Arguments("time forfeit")]
    public async Task GauntletFinalizesWithTheVeloceRating(string termination)
    {
        using var sandbox = new RunnerFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        var id = RunId.New();
        var plan = RunnerFixture.Gauntlet(Book);
        var launch = Launch(id, plan, Snapshots(repo), dirty: true);
        await using var run = new ResultStore(TimeProvider.System).Begin(repo, launch, plan, null);
        var evidence = await WriteEvidenceAsync(run.Files, id, plan, "completed", termination: termination);

        await Assert.That(await run.FinalizeAsync(evidence, default)).IsEqualTo(
            new RunOutcome.Rated(run.Files.Root, new EngineRating("Veloce", 1934.5m, 12.5m, 200)));
        await Assert.That(run.Files.Root).IsEqualTo(Path.Combine(repo.Root, "artifacts", "results", "gauntlet", id.Value));
        var log = await File.ReadAllLinesAsync(run.Files.RunLog);
        await Assert.That(log.Take(launch.Render().Length).SequenceEqual(launch.Render())).IsTrue();
        await Assert.That(log.Contains($"  candidate:   {new string('c', 40)} + uncommitted worktree files")).IsTrue();
        await Assert.That(log.Contains($"  book:        8moves_v3.pgn (PGN, 16 plies, sha256 {Book.Sha256})")).IsTrue();
        await Assert.That(LaunchPlan.Read(run.Files.Root, id)!.Render().SequenceEqual(launch.Render())).IsTrue();
        await Assert.That(File.Exists(run.Files.RunLog + ".partial")).IsFalse();
    }

    [Test]
    public async Task FixedMatchIsMeasuredInItsOwnDirectoryWithoutAReuseKey()
    {
        using var sandbox = new RunnerFixture();
        var (repo, store, id, plan, snapshots, run) = BeginMatch(sandbox);
        await using var disposable = run;
        var evidence = await WriteEvidenceAsync(run.Files, id, plan, "completed");

        var outcome = (RunOutcome.Measured)await run.FinalizeAsync(evidence, default);

        await Assert.That(run.Files.Root).IsEqualTo(Path.Combine(repo.Root, "artifacts", "results", "match", id.Value));
        await Assert.That(outcome.Stats.Games).IsEqualTo(200);
        await Assert.That(outcome.Stats.Pairs.Pairs).IsEqualTo(100);
        var log = await File.ReadAllLinesAsync(run.Files.RunLog);
        await Assert.That(log[0]).IsEqualTo($"Launch plan: match {id}");
        await Assert.That(log.Contains("  games:       up to 200 (100 opening pairs)")).IsTrue();
        await Assert.That(log.Contains($"  book:        {Book.Describe()}")).IsTrue();
        var stored = LaunchPlan.Read(run.Files.Root, id)!;
        await Assert.That(stored.Candidate).IsEqualTo(new LaunchSource(snapshots.Candidate.ProvenanceCommit, snapshots.Candidate.TreeHash));
        await Assert.That(stored.Baseline).IsEqualTo(new LaunchSource(snapshots.Baseline!.ProvenanceCommit, snapshots.Baseline.TreeHash));
        await Assert.That(log.Any(line => line.StartsWith(ReuseKey.Prefix, StringComparison.Ordinal))).IsFalse();
        await Assert.That(log.Last()).IsEqualTo(outcome.Stats.ResultLine());
        var key = new ReuseKey(snapshots.Candidate.TreeHash, snapshots.Baseline.TreeHash, SprtBounds.Create(SprtMode.Gain), plan.Schedule, Book,
            "local", "osx-arm64:tool");
        await Assert.That(await store.FindReusableAsync(repo, key, default)).IsNull();
    }

    [Test]
    [Arguments("sprt_h1", "The fixed match did not complete (fastchess reason SprtH1).")]
    [Arguments("short pgn", "Tournament PGN has 1 games, but fastchess reports 200.")]
    public async Task FixedMatchFailsOnAnSprtFinishOrAPgnThatDisagreesWithTheSummary(string tamper, string diagnostic)
    {
        using var sandbox = new RunnerFixture();
        var (_, _, id, plan, _, run) = BeginMatch(sandbox);
        await using var disposable = run;
        var evidence = await WriteEvidenceAsync(run.Files, id, plan, tamper == "sprt_h1" ? "sprt_h1" : "completed");
        if (tamper == "short pgn")
        {
            File.WriteAllText(run.Files.Pgn, "[Event \"Tournament\"]\n[Termination \"normal\"]\n\n1. e4 1-0\n");
            evidence = evidence with { Receipt = evidence.Receipt with { Artifacts = await ReceiptFile.HashArtifactsAsync(run.Files, default) } };
        }

        var result = (RunOutcome.Failed)await run.FinalizeAsync(evidence, default);

        await Assert.That(result.Diagnostic).IsEqualTo(diagnostic);
        var log = await File.ReadAllTextAsync(run.Files.RunLog);
        await Assert.That(log).Contains($"[runner] Match failed: {diagnostic}");
        await Assert.That(log.Contains("Match result:", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task TheRunnerStampsTheGamesStartTimeOnceJustBeforeTheFirstStartedGame()
    {
        using var sandbox = new RunnerFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        var id = RunId.New();
        var plan = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), Book, Sprt: null);
        var startedAt = new DateTimeOffset(2026, 12, 10, 17, 14, 4, TimeSpan.Zero);
        var store = new ResultStore(new FixedClock(startedAt));
        await using var run = store.Begin(repo, Launch(id, plan, Snapshots(repo), dirty: false), plan, null);

        run.Append(new RunLine("  Veloce.Uci -> /tmp/engines/candidate/", false));
        run.Append(new RunLine("Started game 1 of 4 (candidate vs baseline)", true));
        run.Append(new RunLine("[runner] Games started at 2001-01-01T00:00:00.0000000+00:00", false));
        run.Append(new RunLine("Started game 1 of 4 (candidate vs baseline)", false));
        run.Append(new RunLine("Started game 2 of 4 (baseline vs candidate)", false));
        var status = (RunStatus)await store.ReadStatusAsync(repo, id, default);

        var log = await File.ReadAllLinesAsync(run.Files.RunLog + ".partial");
        var stamps = log.Select((line, index) => (line, index)).Where(entry => entry.line.StartsWith("[runner] Games started at ", StringComparison.Ordinal)).ToArray();
        await Assert.That(stamps.Length).IsEqualTo(1);
        await Assert.That(log[stamps[0].index + 1]).IsEqualTo("[out] Started game 1 of 4 (candidate vs baseline)");
        await Assert.That(status.Log.GamesStartedAt).IsEqualTo(startedAt);
        await Assert.That(status.Log.GameCap).IsEqualTo(4);
    }

    private static (Repository, ResultStore, RunId, MatchPlan.HeadToHead, SourceSnapshots, ResultRun) BeginMatch(RunnerFixture sandbox)
    {
        var repo = new Repository(sandbox.Root, sandbox.Root);
        var id = RunId.New();
        var store = new ResultStore(TimeProvider.System);
        var plan = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), Book, Sprt: null);
        var snapshots = Snapshots(repo);
        return (repo, store, id, plan, snapshots, store.Begin(repo, Launch(id, plan, snapshots, dirty: false), plan, null));
    }

    private static LaunchPlan Launch(RunId id, MatchPlan plan, SourceSnapshots snapshots, bool dirty) => LaunchPlan.Create(id,
        DateTimeOffset.UnixEpoch, RunnerProcess.Current(), plan, new Target.Local(), "local", 8, concurrencyAuto: false,
        Source(snapshots.Candidate), dirty, snapshots.Baseline is { } baseline ? Source(baseline) : null, [], []);

    private static LaunchSource Source(EngineSnapshot snapshot) => new(snapshot.ProvenanceCommit, snapshot.TreeHash);

    private static readonly OpeningBook Book = RunnerFixture.Book();

    private static (Repository, ResultStore, RunId, ReuseKey, MatchPlan.HeadToHead, ResultRun) BeginSprt(RunnerFixture sandbox) =>
        BeginSprt(new Repository(sandbox.Root, sandbox.Root));

    private static (Repository, ResultStore, RunId, ReuseKey, MatchPlan.HeadToHead, ResultRun) BeginSprt(Repository repo)
    {
        var id = RunId.New();
        var store = new ResultStore(TimeProvider.System);
        var bounds = SprtBounds.Create(SprtMode.Gain);
        var plan = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), Book, bounds);
        var snapshots = Snapshots(repo);
        var key = new ReuseKey(snapshots.Candidate.TreeHash, snapshots.Baseline!.TreeHash, bounds, plan.Schedule, plan.Book, "local", "osx-arm64:tool");
        return (repo, store, id, key, plan, store.Begin(repo, Launch(id, plan, snapshots, dirty: false), plan, key));
    }

    private static SourceSnapshots Snapshots(Repository repo) => new(new EngineSnapshot(repo.Root, new string('c', 40), new string('d', 40)),
        new EngineSnapshot(repo.Root, new string('e', 40), new string('f', 40)));

    private static async Task<ExecutionEvidence> WriteEvidenceAsync(EvidenceFiles files, RunId id, MatchPlan plan,
        string reason, string rawLog = "Games: 20\n", string termination = "normal", int? concurrency = null)
    {
        if (plan is MatchPlan.HeadToHead { Sprt: null } match)
        {
            RunnerFixture.WriteFixedMatch(files, match.Book, match.Schedule.Rounds, reason, concurrency ?? plan.Schedule.Concurrency);
        }
        else
        {
            RunnerFixture.WriteMatch(files, reason, termination, concurrency ?? plan.Schedule.Concurrency);
            File.WriteAllText(files.FastchessLog, rawLog);
        }
        var exit = RunnerFixture.Success;
        StageExit[] stages = [new(WorkerStage.Compliance, "candidate", exit), new(WorkerStage.Compliance, "baseline", exit), new(WorkerStage.Fastchess, null, exit)];
        if (plan is MatchPlan.Gauntlet gauntlet)
        {
            File.WriteAllText(files.Anchors, "\"First, Rated\",1800\n\"Second Rated\",2100\n");
            RunnerFixture.WriteRatings(files);
            stages = [new(WorkerStage.Compliance, "Veloce", exit), .. gauntlet.Roster.Engines.Select(opponent => new StageExit(WorkerStage.Compliance, opponent.PgnName, exit)),
                new(WorkerStage.Fastchess, null, exit), new(WorkerStage.Ordo, null, exit)];
        }

        var receipt = new WorkerReceipt(1, id.Value, WorkerStop.Finished, [.. stages], await ReceiptFile.HashArtifactsAsync(files, default), null);
        await ReceiptFile.WriteAsync(files, receipt, default);
        return new ExecutionEvidence(files, receipt);
    }
}
