using Veloce.Runner.Domain;
using Veloce.Runner.Spsa;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Spsa;

public class SpsaStatusTests
{
    private static readonly DateTimeOffset Started = SpsaFixture.PlannedAt;
    private static readonly DateTimeOffset BatchesStarted = Started.AddMinutes(4);
    private static readonly DateTimeOffset Now = BatchesStarted.AddMinutes(2);
    private const string Leased = "Leased i-0a6e8aadfb7052cb7 (c7a.16xlarge, us-east-2a). Watchdog deadline 2026-12-18T15:19:00.0000000+00:00.";
    private const string Terminated = "Terminated i-0a6e8aadfb7052cb7.";

    [Test]
    public async Task ALiveRemoteTuneShowsProgressPaceValuesAndWhereToFollowIt()
    {
        using var sandbox = new RunnerFixture();
        var folder = Tune(sandbox, games: 640);
        await using var writer = SpsaFixture.Begin(folder, RunnerProcess.Current(), pairCap: 320, concurrency: 63, SpsaFixture.RemoteTarget, Started);
        writer.Log(new RunLine(Leased, false));
        writer.Append(SessionStart(session: 1, pairsApplied: 0, BatchesStarted));
        writer.Append(Applied(batch: 1, pairsApplied: 8, margin: 81.25, at: Now.AddSeconds(-70), wins: 6, losses: 4));
        writer.Append(Applied(batch: 0, pairsApplied: 16, margin: 79.0625, at: Now.AddSeconds(-30), wins: 11, losses: 9));

        var status = await ReadAsync(sandbox);

        await Assert.That(string.Join('\n', status.Render(Now))).IsEqualTo($"""
            spsa 20261218-101500-1a2b3c4d: tuning (runner pid {Environment.ProcessId}, last batch 30s ago)
              target:   remote aws:us-east-2:c7a.16xlarge, 64 cores, lease limit 5h 00m (session 1)
              settings: tc 5+0.05, 1 thread, 16 MB hash, concurrency 63, batches of 8 pairs, UHO_Lichess_4852_v1.epd
              games:    32 of 640 (5.0%)
              score:    plus 11 W, 9 L, 12 D
              eta:      38m 00s at 16 games/min
              values:   Tune_ReverseFutilityMargin     79 (79.06, start 80, range 30..330)
                        Tune_QuietMovePruningMaxDepth  3 (3.25, start 3, range 1..6)
              folder:   {folder.Root}
              follow:   tail -f {folder.Root}/run.log
            """);
    }

    [Test]
    public async Task ATuneWarnsWhenItsPaceOutrunsTheLease()
    {
        using var sandbox = new RunnerFixture();
        var folder = Tune(sandbox, games: 60_000);
        await using var writer = SpsaFixture.Begin(folder, RunnerProcess.Current(), pairCap: 30_000, concurrency: 63, SpsaFixture.RemoteTarget, Started);
        writer.Append(SessionStart(session: 1, pairsApplied: 0, BatchesStarted));
        writer.Append(Applied(batch: 0, pairsApplied: 800, margin: 81.25, at: Now));

        var lines = (await ReadAsync(sandbox)).Render(Now);

        await Assert.That(lines.Contains("  eta:      5d 1h at 8 games/min")).IsTrue();
        await Assert.That(lines.Contains("  warning:  at this pace the lease ends before the game cap; the tune will stop and can be resumed")).IsTrue();
    }

    [Test]
    public async Task BeforeItsFirstBatchIsDispatchedALiveSessionIsPreparing()
    {
        using var sandbox = new RunnerFixture();
        var folder = Tune(sandbox, games: 640);
        await using var writer = SpsaFixture.Begin(folder, RunnerProcess.Current(), pairCap: 320, target: SpsaFixture.RemoteTarget, now: Started);
        var silent = (await ReadAsync(sandbox)).Render(Now);
        writer.Log(new RunLine(Leased, false));
        File.SetLastWriteTimeUtc(folder.LogPath, Now.AddSeconds(-4).UtcDateTime);

        var lines = (await ReadAsync(sandbox)).Render(Now);

        await Assert.That(silent[0]).IsEqualTo($"spsa {SpsaFixture.Id}: preparing (runner pid {Environment.ProcessId}, no output yet)");
        await Assert.That(lines[0]).IsEqualTo($"spsa {SpsaFixture.Id}: preparing (runner pid {Environment.ProcessId}, last output 4s ago)");
        await Assert.That(lines.Contains("  games:    0 of 640 (0.0%)")).IsTrue();
        await Assert.That(lines.Contains("  values:   Tune_ReverseFutilityMargin     80 (80.00, start 80, range 30..330)")).IsTrue();
        await Assert.That(lines.Any(line => line.StartsWith("  eta:", StringComparison.Ordinal) || line.StartsWith("  warning:", StringComparison.Ordinal)
            || line.StartsWith("  resume:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments("Canceled", false, "stopped: canceled", "just spsa resume 20261218-101500-1a2b3c4d")]
    [Arguments("LeaseEnding", true, "stopped: the lease was ending", "just spsa resume 20261218-101500-1a2b3c4d --remote")]
    [Arguments(null, true, "stopped: the runner exited without recording why", "just spsa resume 20261218-101500-1a2b3c4d --remote")]
    public async Task AStoppedTuneSaysWhyAndHowToResumeIt(string? stop, bool remote, string headline, string resume)
    {
        using var sandbox = new RunnerFixture();
        var folder = Tune(sandbox, games: 640);
        await using (var writer = SpsaFixture.Begin(folder, await SpsaFixture.ExitedRunnerAsync(), pairCap: 320,
            target: remote ? SpsaFixture.RemoteTarget : SpsaFixture.LocalTarget, now: Started))
        {
            writer.Append(SessionStart(session: 1, pairsApplied: 0, BatchesStarted));
            writer.Append(Applied(batch: 0, pairsApplied: 8, margin: 81.25, at: Now));
            if (stop is not null)
                writer.End(Now, Enum.Parse<SpsaStop>(stop));
        }

        var lines = (await ReadAsync(sandbox)).Render(Now.AddHours(1));

        await Assert.That(lines[0]).IsEqualTo($"spsa {SpsaFixture.Id}: {headline}");
        await Assert.That(lines.Contains("  games:    16 of 640 (2.5%)")).IsTrue();
        await Assert.That(lines.Contains($"  resume:   {resume}")).IsTrue();
        await Assert.That(lines.Any(line => line.StartsWith("  eta:", StringComparison.Ordinal) || line.StartsWith("  warning:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ATuneAtItsCapIsFinishedEvenIfTheRunnerDiedBeforeRecordingIt(bool recorded)
    {
        using var sandbox = new RunnerFixture();
        var folder = Tune(sandbox, games: 16);
        await using (var writer = SpsaFixture.Begin(folder, await SpsaFixture.ExitedRunnerAsync(), pairCap: 8, now: Started))
        {
            writer.Append(SessionStart(session: 1, pairsApplied: 0, BatchesStarted));
            writer.Append(Applied(batch: 0, pairsApplied: 8, margin: 81.25, at: Now));
            if (recorded)
                writer.End(Now, SpsaStop.ReachedCap);
        }

        var lines = (await ReadAsync(sandbox)).Render(Now);

        await Assert.That(lines[0]).IsEqualTo($"spsa {SpsaFixture.Id}: finished: the tune reached its game cap");
        await Assert.That(lines.Contains("  games:    16 of 16 (100.0%)")).IsTrue();
        await Assert.That(lines.Contains("  values:   Tune_ReverseFutilityMargin     81 (81.25, start 80, range 30..330)")).IsTrue();
        await Assert.That(lines.Any(line => line.StartsWith("  resume:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task AFailedSessionShowsItsDiagnosticAndStaysResumable()
    {
        using var sandbox = new RunnerFixture();
        var folder = Tune(sandbox, games: 640);
        await using (var writer = SpsaFixture.Begin(folder, RunnerProcess.Current(), pairCap: 320, now: Started))
            writer.End(Now, SpsaStop.Failed, "4 consecutive batches were lost. The last one: fastchess ended with exit 255.");

        var lines = (await ReadAsync(sandbox)).Render(Now);

        await Assert.That(lines[0]).IsEqualTo(
            $"spsa {SpsaFixture.Id}: failed: 4 consecutive batches were lost. The last one: fastchess ended with exit 255.");
        await Assert.That(lines.Contains($"  resume:   just spsa resume {SpsaFixture.Id}")).IsTrue();
    }

    [Test]
    [Arguments(true, false, false, true)]
    [Arguments(true, true, false, false)]
    [Arguments(false, false, true, false)]
    [Arguments(true, true, true, true)]
    public async Task OnlyTheNewestSessionsUnterminatedLeaseWarnsAboutARunningMachine(bool firstLeased, bool firstTerminated, bool resumed,
        bool warns)
    {
        using var sandbox = new RunnerFixture();
        var folder = Tune(sandbox, games: 640);
        var dead = await SpsaFixture.ExitedRunnerAsync();
        await using (var first = SpsaFixture.Begin(folder, dead, pairCap: 320, target: SpsaFixture.RemoteTarget, now: Started))
        {
            if (firstLeased)
                first.Log(new RunLine(Leased, false));
            if (firstTerminated)
                first.Log(new RunLine(Terminated, false));
        }

        if (resumed)
        {
            await using var second = SpsaFixture.Begin(folder, dead, pairCap: 320, target: SpsaFixture.RemoteTarget, now: Started.AddHours(6));
            if (firstLeased)
                second.Log(new RunLine(Leased, false));
        }

        var lines = (await ReadAsync(sandbox)).Render(Started.AddHours(7));

        await Assert.That(lines.Contains("  warning:  the remote machine may still be running; check just remote status")).IsEqualTo(warns);
        await Assert.That(lines[1]).EndsWith(resumed ? "(session 2)" : "(session 1)");
    }

    [Test]
    public async Task AFolderWithoutAPlanIsUnknownButStillPointsAtItsFiles()
    {
        using var sandbox = new RunnerFixture();
        var folder = SpsaFixture.Folder(sandbox);

        var lines = (await ReadAsync(sandbox)).Render(Now);

        await Assert.That(lines.SequenceEqual([
            $"spsa {SpsaFixture.Id}: unknown: no readable plan.json and session.json",
            $"  folder:   {folder.Root}",
            $"  follow:   tail -f {folder.Root}/run.log"
        ])).IsTrue();
    }

    [Test]
    public async Task StatusFindsATuneByIdAndAsTheNewestRunAmongTheOtherKinds()
    {
        using var sandbox = new RunnerFixture();
        Directory.CreateDirectory(Path.Combine(sandbox.Root, "artifacts", "results", "sprt", "20261217-090000-00000001"));
        Tune(sandbox, games: 640);
        var store = new ResultStore(new FixedClock(Now));
        var repo = SpsaFixture.Repo(sandbox);

        var newest = await store.ReadStatusAsync(repo, null, default);
        var byId = await store.ReadStatusAsync(repo, SpsaFixture.Id, default);
        Directory.CreateDirectory(Path.Combine(sandbox.Root, "artifacts", "results", "match", "20261219-090000-00000002"));
        var afterALaterMatch = await store.ReadStatusAsync(repo, null, default);

        await Assert.That(newest is SpsaStatus { Plan.RunId: "20261218-101500-1a2b3c4d" }).IsTrue();
        await Assert.That(byId is SpsaStatus).IsTrue();
        await Assert.That(afterALaterMatch is RunStatus { Kind: "match" }).IsTrue();
    }

    private static SpsaRunFolder Tune(RunnerFixture sandbox, int games)
    {
        var folder = SpsaFixture.Folder(sandbox);
        folder.WritePlan(SpsaFixture.Plan(games));
        return folder;
    }

    private static async Task<IRunStatus> ReadAsync(RunnerFixture sandbox) =>
        await new ResultStore(new FixedClock(Now)).ReadStatusAsync(SpsaFixture.Repo(sandbox), null, default);

    private static SpsaJournalEntry SessionStart(int session, long pairsApplied, DateTimeOffset at) =>
        new(session, at, null, pairsApplied, 63, BatchScore.Zero, [80, 3]);

    private static SpsaJournalEntry Applied(long batch, long pairsApplied, double margin, DateTimeOffset at, int wins = 5, int losses = 4) =>
        SpsaFixture.Entry(batch, pairsApplied, nextBatch: 64 + batch, margin, at: at, wins: wins, losses: losses) with
        {
            TotalScore = new BatchScore(wins, losses, (int)(2 * pairsApplied) - wins - losses)
        };
}
