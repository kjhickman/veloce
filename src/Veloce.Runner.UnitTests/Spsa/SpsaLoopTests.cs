using System.Collections.Immutable;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Spsa;

namespace Veloce.Runner.UnitTests.Spsa;

public class SpsaLoopTests
{
    private static readonly DateTimeOffset Now = SpsaFixture.PlannedAt;
    private static readonly ImmutableArray<int> ThreeSlots = [1, 1, 1];

    [Test]
    public async Task ThreeBatchesStayInFlightAndEachFinishLaunchesAReplacementUntilTheCap()
    {
        using var sandbox = new RunnerFixture();
        var tune = await Tune.StartAsync(sandbox, pairCap: 10, batchPairs: 2);
        var machine = new FakeSpsaMachine();

        var run = tune.RunAsync(machine, ThreeSlots);
        var inFlightAtStart = machine.Launches.Count;
        machine.Launches[1].Play(wins: 3, losses: 1);
        var fourth = await machine.NextLaunchAsync(skip: 3);
        machine.Launches[0].Play(2, 2);
        var fifth = await machine.NextLaunchAsync();
        foreach (var launch in machine.Launches.Where(launch => !launch.Completion.Task.IsCompleted).ToList())
            launch.Play(1, 1);
        var end = await run;

        await Assert.That(inFlightAtStart).IsEqualTo(3);
        await Assert.That(machine.Launches.Select(launch => launch.Batch).SequenceEqual([0L, 1, 2, 3, 4])).IsTrue();
        await Assert.That((fourth.Batch, fifth.Batch)).IsEqualTo((3L, 4L));
        await Assert.That(end.Stop).IsEqualTo(SpsaStop.ReachedCap);
        await Assert.That(end.Progress.PairsApplied).IsEqualTo(10);
        await Assert.That(end.Progress.TotalScore).IsEqualTo(new BatchScore(8, 6, 6));
        await Assert.That(tune.Folder.ReadJournal()[^1].PairsApplied).IsEqualTo(10);
    }

    [Test]
    public async Task AnAppliedBatchMovesThetaTowardItsWinnerUsingTheIterationItWasDispatchedAt()
    {
        using var sandbox = new RunnerFixture();
        var tune = await Tune.StartAsync(sandbox, pairCap: 16, batchPairs: 2);
        var machine = new FakeSpsaMachine();

        var run = tune.RunAsync(machine, ThreeSlots);
        machine.Launches[0].Play(wins: 4, losses: 0);
        var replacement = await machine.NextLaunchAsync(skip: 3);
        machine.Launches[1].Play(wins: 0, losses: 4);
        await machine.NextLaunchAsync();
        tune.Cancel();
        await run;

        var applied = tune.Folder.ReadJournal().Where(entry => entry.Batch is not null).ToList();
        var first = applied[0].Batch!;
        var second = applied[1].Batch!;
        await Assert.That(Math.Sign(applied[0].Theta[0] - 80)).IsEqualTo(first.Signs[0]);
        await Assert.That(Math.Sign(applied[1].Theta[0] - applied[0].Theta[0])).IsEqualTo(-second.Signs[0]);
        await Assert.That((first.Index, first.K, second.Index, second.K)).IsEqualTo((0L, 1L, 1L, 1L));
        await Assert.That(applied.Select(entry => entry.PairsApplied).SequenceEqual([2L, 4L])).IsTrue();
        await Assert.That(SpsaFixture.OptionsOf(replacement.Arguments, "plus")[2]).IsNotEqualTo(SpsaFixture.OptionsOf(replacement.Arguments, "minus")[2]);
        await Assert.That(SpsaFixture.OptionsOf(machine.Launches[0].Arguments, "plus")[2])
            .IsEqualTo($"option.Tune_ReverseFutilityMargin={first.Plus[0]}");
    }

    [Test]
    public async Task TheLastBatchIsShortenedToLandOnTheCapAndASlotNeverOutnumbersItsGames()
    {
        using var sandbox = new RunnerFixture();
        var tune = await Tune.StartAsync(sandbox, pairCap: 5, batchPairs: 2);
        var machine = new FakeSpsaMachine(launch => SpsaFixture.Played(1, 1, 2 * launch.Pairs - 2));

        var end = await tune.RunAsync(machine, [3]);

        await Assert.That(machine.Launches.Select(launch => launch.Pairs).SequenceEqual([2, 2, 1])).IsTrue();
        await Assert.That(machine.Launches.Select(launch => launch.Concurrency).SequenceEqual([3, 3, 2])).IsTrue();
        await Assert.That(end).IsEqualTo(new SpsaLoopEnd(SpsaStop.ReachedCap, end.Progress with { PairsApplied = 5, NextBatch = 3 }));
    }

    [Test]
    public async Task ALostBatchIsLoggedNeverAppliedAndItsPairsArePlayedAgainUnderANewIndex()
    {
        using var sandbox = new RunnerFixture();
        var tune = await Tune.StartAsync(sandbox, pairCap: 4, batchPairs: 2);
        var machine = new FakeSpsaMachine(launch => launch.Batch == 0
            ? SpsaFixture.Played(4, 0, 0, extraOutput: "Warning; plus doesn't have option Tune_ReverseFutilityMargin")
            : SpsaFixture.Played(1, 1, 2));

        var end = await tune.RunAsync(machine, [1]);

        var journal = tune.Folder.ReadJournal();
        await Assert.That(machine.Launches.Select(launch => launch.Batch).SequenceEqual([0L, 1, 2])).IsTrue();
        await Assert.That(journal.Where(entry => entry.Batch is not null).Select(entry => entry.Batch!.Index).SequenceEqual([1L, 2])).IsTrue();
        await Assert.That(end.Progress.TotalScore).IsEqualTo(new BatchScore(2, 2, 4));
        await Assert.That(end.Progress.Theta[0]).IsEqualTo(80.0);
        await Assert.That(tune.Lines.Single(line => line.Contains("lost", StringComparison.Ordinal)))
            .IsEqualTo("batch 0 lost: the engine rejected a tuned option. Warning; plus doesn't have option Tune_ReverseFutilityMargin");
    }

    [Test]
    public async Task AWaveOfLostBatchesFailsTheSessionAndStopsWhatIsInFlight()
    {
        using var sandbox = new RunnerFixture();
        var tune = await Tune.StartAsync(sandbox, pairCap: 100, batchPairs: 2);
        var machine = new FakeSpsaMachine(launch => launch.Batch > 0
            ? new SpsaBatchOutput(new ChildExit(255, null, false), "", "ssh: connect to host 198.51.100.20 port 22: Connection refused", "")
            : null);

        var run = tune.RunAsync(machine, [1, 1]);

        await Assert.That(async () => await run).Throws<RunnerException>()
            .WithMessageContaining("4 consecutive batches were lost").And.WithMessageContaining("Connection refused");
        await Assert.That(machine.Launches.Count).IsEqualTo(5);
        await Assert.That(machine.Launches[0].Completion.Task.Result.Exit.Canceled).IsTrue();
        await Assert.That(tune.Folder.ReadJournal().All(entry => entry.Batch is null)).IsTrue();
    }

    [Test]
    public async Task NoBatchIsLaunchedThatWouldOutliveTheLease()
    {
        using var sandbox = new RunnerFixture();
        var clock = new ManualClock(Now);
        var tune = await Tune.StartAsync(sandbox, pairCap: 100, batchPairs: 2, clock);
        var machine = new FakeSpsaMachine { Deadline = Now.AddSeconds(100) };

        var run = tune.RunAsync(machine, [1, 1]);
        clock.Advance(TimeSpan.FromSeconds(20));
        machine.Launches[0].Play(1, 1);
        var replacement = await machine.NextLaunchAsync(skip: 2);
        clock.Advance(TimeSpan.FromSeconds(40));
        machine.Launches[1].Play(1, 1);
        replacement.Play(1, 1);
        var end = await run;

        await Assert.That(machine.Launches.Count).IsEqualTo(3);
        await Assert.That(end.Stop).IsEqualTo(SpsaStop.LeaseEnding);
        await Assert.That(end.Progress.PairsApplied).IsEqualTo(6);
    }

    [Test]
    [Arguments(30, "Canceled")]
    [Arguments(100, "LeaseEnding")]
    public async Task AnInterruptAppliesNothingInFlightAndTheLeaseDeadlineIsACleanStop(int secondsIn, string stop)
    {
        using var sandbox = new RunnerFixture();
        var clock = new ManualClock(Now);
        var tune = await Tune.StartAsync(sandbox, pairCap: 100, batchPairs: 2, clock);
        var machine = new FakeSpsaMachine { Deadline = Now.AddSeconds(100) };

        var run = tune.RunAsync(machine, ThreeSlots);
        clock.Advance(TimeSpan.FromSeconds(secondsIn));
        tune.Cancel();
        var end = await run;

        await Assert.That(end.Stop).IsEqualTo(Enum.Parse<SpsaStop>(stop));
        await Assert.That(end.Progress.PairsApplied).IsEqualTo(0);
        await Assert.That(machine.Launches.All(launch => launch.Completion.Task.Result.Exit.Canceled)).IsTrue();
        await Assert.That(tune.Folder.ReadJournal().Single().NextBatch).IsEqualTo(3);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AResumedSessionNeverDispatchesABatchIndexAnEarlierSessionUsed(bool applyOneBeforeTheCrash)
    {
        using var sandbox = new RunnerFixture();
        var tune = await Tune.StartAsync(sandbox, pairCap: 16, batchPairs: 2);
        var first = new FakeSpsaMachine();
        var crashed = tune.RunAsync(first, ThreeSlots);
        if (applyOneBeforeTheCrash)
        {
            first.Launches[1].Play(3, 1);
            await first.NextLaunchAsync(skip: 3);
        }

        tune.Cancel();
        await crashed;
        var resumed = await Tune.ResumeAsync(tune);
        var second = new FakeSpsaMachine(launch => SpsaFixture.Played(1, 1, 2));

        var end = await resumed.RunAsync(second, ThreeSlots);

        var appliedBefore = applyOneBeforeTheCrash ? 2 : 0;
        var usedBefore = first.Launches.Select(launch => launch.Batch).ToList();
        await Assert.That(usedBefore.Count).IsEqualTo(applyOneBeforeTheCrash ? 4 : 3);
        await Assert.That(second.Launches.Select(launch => launch.Batch).Intersect(usedBefore).Any()).IsFalse();
        await Assert.That(second.Launches[0].Batch).IsEqualTo(usedBefore.Max() + 1);
        await Assert.That(second.Launches.Count).IsEqualTo((16 - appliedBefore) / 2);
        await Assert.That(end.Stop).IsEqualTo(SpsaStop.ReachedCap);
        await Assert.That(end.Progress.PairsApplied).IsEqualTo(16);
        await Assert.That(resumed.Folder.ReadJournal().Where(entry => entry.Batch is not null).Select(entry => (entry.Session, entry.Batch!.K)).First(entry => entry.Session == 2))
            .IsEqualTo((2, appliedBefore + 1L));
    }

    [Test]
    [Arguments(0, 100, 0, false)]
    [Arguments(0, 100, 60, false)]
    [Arguments(30, 100, 60, true)]
    [Arguments(20, 100, 60, false)]
    [Arguments(100, 100, 0, true)]
    public async Task ALeaseIsEndingOnceTheSlowestRecentBatchWouldNotFit(int secondsIn, int deadlineIn, int slowestSeconds, bool ending)
    {
        double[] recent = slowestSeconds == 0 ? [] : [slowestSeconds / 2.0, slowestSeconds];

        await Assert.That(SpsaLoop.LeaseEnding(Now.AddSeconds(secondsIn), Now.AddSeconds(deadlineIn), recent)).IsEqualTo(ending);
        await Assert.That(SpsaLoop.LeaseEnding(Now.AddSeconds(secondsIn), null, recent)).IsFalse();
    }

    private sealed class Tune(SpsaRunFolder folder, SpsaPlan plan, long pairCap, TimeProvider clock, SpsaSessionWriter writer, List<string> lines)
    {
        private readonly CancellationTokenSource interrupt = new();

        public SpsaRunFolder Folder => folder;
        public List<string> Lines => lines;

        public static async Task<Tune> StartAsync(RunnerFixture sandbox, long pairCap, int batchPairs, TimeProvider? clock = null)
        {
            var folder = SpsaFixture.Folder(sandbox);
            var plan = SpsaFixture.Plan((int)(2 * pairCap), batchPairs);
            folder.WritePlan(plan);
            return await OpenAsync(folder, plan, pairCap, clock ?? new FixedClock(Now));
        }

        public static Task<Tune> ResumeAsync(Tune stopped) => OpenAsync(stopped.Folder, stopped.Plan, stopped.PairCap, stopped.Clock);

        public async Task<SpsaLoopEnd> RunAsync(FakeSpsaMachine machine, ImmutableArray<int> slots)
        {
            await using (writer)
                return await new SpsaLoop(clock).RunAsync(plan, SpsaProgress.From(plan, folder.ReadJournal()), pairCap, slots, machine, writer,
                    interrupt.Token);
        }

        public void Cancel() => interrupt.Cancel();

        private SpsaPlan Plan => plan;
        private long PairCap => pairCap;
        private TimeProvider Clock => clock;

        private static async Task<Tune> OpenAsync(SpsaRunFolder folder, SpsaPlan plan, long pairCap, TimeProvider clock)
        {
            var lines = new List<string>();
            var writer = SpsaFixture.Begin(folder, await SpsaFixture.ExitedRunnerAsync(), pairCap, lines: lines);
            return new Tune(folder, plan, pairCap, clock, writer, lines);
        }
    }
}
