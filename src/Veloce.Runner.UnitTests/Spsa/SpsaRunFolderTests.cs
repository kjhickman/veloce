using Veloce.Runner.Domain;
using Veloce.Runner.Spsa;

namespace Veloce.Runner.UnitTests.Spsa;

public class SpsaRunFolderTests
{
    [Test]
    public async Task ThePlanRoundTripsAndIsWrittenOnce()
    {
        using var sandbox = new RunnerFixture();
        var folder = SpsaFixture.Folder(sandbox);
        var plan = SpsaFixture.Plan(60_000, 8, SpsaFixture.Margin with { Start = 300 }, SpsaFixture.Depth);

        folder.WritePlan(plan);
        var read = SpsaRunFolder.Open(SpsaFixture.Repo(sandbox), SpsaFixture.Id).ReadPlan()!;

        await Assert.That(read with { Parameters = plan.Parameters }).IsEqualTo(plan);
        await Assert.That(read.Parameters.SequenceEqual(plan.Parameters)).IsTrue();
        await Assert.That(() => folder.WritePlan(plan)).Throws<RunnerException>();
        await Assert.That(folder.Root).IsEqualTo(Path.Combine(sandbox.Root, "artifacts", "results", "spsa", SpsaFixture.Id.Value));
    }

    [Test]
    [Arguments("""{"schemaVersion":1,""")]
    [Arguments("{}")]
    public async Task AnUnreadablePlanIsNoPlan(string json)
    {
        using var sandbox = new RunnerFixture();
        var folder = SpsaFixture.Folder(sandbox);
        File.WriteAllText(Path.Combine(folder.Root, "plan.json"), json);

        await Assert.That(folder.ReadPlan()).IsNull();
    }

    [Test]
    public async Task APlanForAnotherRunOrWithAnInvalidParameterIsNoPlan()
    {
        using var sandbox = new RunnerFixture();
        var other = SpsaRunFolder.Create(SpsaFixture.Repo(sandbox), RunId.Parse("20261218-101500-00000001"));
        other.WritePlan(SpsaFixture.Plan());
        var folder = SpsaFixture.Folder(sandbox);
        folder.WritePlan(SpsaFixture.Plan(64, 8, SpsaFixture.Margin with { Start = 400 }));

        await Assert.That(other.ReadPlan()).IsNull();
        await Assert.That(folder.ReadPlan()).IsNull();
    }

    [Test]
    public async Task ATuneWithoutAJournalStartsAtThePlanStartValues()
    {
        using var sandbox = new RunnerFixture();
        var folder = SpsaFixture.Folder(sandbox);
        var plan = SpsaFixture.Plan(64, 8, SpsaFixture.Margin with { Start = 300 }, SpsaFixture.Depth);

        var progress = SpsaProgress.From(plan, folder.ReadJournal());

        await Assert.That(progress.Theta.SequenceEqual([300.0, 3.0])).IsTrue();
        await Assert.That(progress with { Theta = default }).IsEqualTo(new SpsaProgress(default, 0, 0, BatchScore.Zero));
    }

    [Test]
    public async Task TheLastJournalLineIsTheStateAResumeContinuesFrom()
    {
        using var sandbox = new RunnerFixture();
        var folder = SpsaFixture.Folder(sandbox);
        await using (var writer = SpsaFixture.Begin(folder, await SpsaFixture.ExitedRunnerAsync()))
        {
            writer.Append(SpsaFixture.Entry(batch: 2, pairsApplied: 8, nextBatch: 7, margin: 81.25));
            writer.Append(SpsaFixture.Entry(batch: 0, pairsApplied: 16, nextBatch: 9, margin: 79.0625, wins: 3, losses: 9));
        }

        var journal = SpsaRunFolder.Open(SpsaFixture.Repo(sandbox), SpsaFixture.Id).ReadJournal();
        var progress = SpsaProgress.From(SpsaFixture.Plan(), journal);

        await Assert.That(journal.Length).IsEqualTo(2);
        await Assert.That(journal[0].Batch!.Plus.SequenceEqual([95, 3])).IsTrue();
        await Assert.That(progress.Theta.SequenceEqual([79.0625, 3.25])).IsTrue();
        await Assert.That(progress.PairsApplied).IsEqualTo(16);
        await Assert.That(progress.NextBatch).IsEqualTo(9);
        await Assert.That(progress.TotalScore).IsEqualTo(new BatchScore(3, 9, 4));
    }

    [Test]
    public async Task ATornLastLineIsIgnoredByReadersAndRemovedByTheNextSession()
    {
        using var sandbox = new RunnerFixture();
        var folder = SpsaFixture.Folder(sandbox);
        var journalPath = Path.Combine(folder.Root, "journal.ndjson");
        var dead = await SpsaFixture.ExitedRunnerAsync();
        await using (var writer = SpsaFixture.Begin(folder, dead))
            writer.Append(SpsaFixture.Entry(batch: 0, pairsApplied: 8, nextBatch: 2, margin: 81.25));
        var intact = File.ReadAllText(journalPath);
        File.AppendAllText(journalPath, intact[..(intact.Length / 2)]);

        var readWhileTorn = folder.ReadJournal();
        var tornLength = new FileInfo(journalPath).Length;
        await using (var writer = SpsaFixture.Begin(folder, dead))
            writer.Append(SpsaFixture.Entry(batch: 1, pairsApplied: 16, nextBatch: 3, margin: 80.5, session: 2));

        await Assert.That(readWhileTorn.Length).IsEqualTo(1);
        await Assert.That(tornLength).IsGreaterThan(intact.Length);
        await Assert.That(File.ReadAllText(journalPath)).StartsWith(intact + "{\"session\":2,");
        await Assert.That(folder.ReadJournal().Select(entry => entry.PairsApplied).SequenceEqual([8L, 16L])).IsTrue();
    }

    [Test]
    public async Task ACorruptLineBeforeTheEndFailsInsteadOfBeingSkipped()
    {
        using var sandbox = new RunnerFixture();
        var folder = SpsaFixture.Folder(sandbox);
        await using (var writer = SpsaFixture.Begin(folder, await SpsaFixture.ExitedRunnerAsync()))
            writer.Append(SpsaFixture.Entry(batch: 0, pairsApplied: 8, nextBatch: 2, margin: 81.25));
        var journalPath = Path.Combine(folder.Root, "journal.ndjson");
        File.WriteAllText(journalPath, "{\"session\":1}\n" + File.ReadAllText(journalPath));

        await Assert.That(() => folder.ReadJournal()).Throws<RunnerException>().WithMessageContaining("Line 1 of journal");
    }

    [Test]
    public async Task ASessionRefusesToStartWhileThePreviousRunnerIsAliveAndHasNotEnded()
    {
        using var sandbox = new RunnerFixture();
        var folder = SpsaFixture.Folder(sandbox);
        var first = SpsaFixture.Begin(folder, RunnerProcess.Current());

        await Assert.That(() => SpsaFixture.Begin(folder, RunnerProcess.Current())).Throws<RunnerException>()
            .WithMessageContaining($"still running (runner pid {Environment.ProcessId})");
        await Assert.That(folder.ReadSession()!.Number).IsEqualTo(1);

        first.End(SpsaFixture.PlannedAt, SpsaStop.Canceled);
        await first.DisposeAsync();
        await using var second = SpsaFixture.Begin(folder, RunnerProcess.Current());

        await Assert.That(folder.ReadSession()!.Number).IsEqualTo(2);
    }

    [Test]
    public async Task EachSessionRecordsItsNumberTargetCapLogStartAndHowItEnded()
    {
        using var sandbox = new RunnerFixture();
        var folder = SpsaFixture.Folder(sandbox);
        var dead = await SpsaFixture.ExitedRunnerAsync();
        var lines = new List<string>();
        await using (var first = SpsaFixture.Begin(folder, dead, pairCap: 32, lines: lines))
        {
            first.Diagnostic("batch 0 k 1: plus 6-5-5; 8 of 32 pairs");
            first.Log(new RunLine("Leased i-0123456789abcdef0 (c7a.16xlarge, us-east-2a).\nsecond line", false));
            first.Log(new RunLine("ssh: connection reset", true));
            first.End(SpsaFixture.PlannedAt.AddMinutes(5), SpsaStop.Failed, "63 consecutive batches were lost");
        }

        var ended = folder.ReadSession()!;
        var logAfterFirst = File.ReadAllText(folder.LogPath);
        await using (SpsaFixture.Begin(folder, dead, pairCap: 48, concurrency: 63, target: SpsaFixture.RemoteTarget, now: SpsaFixture.PlannedAt.AddHours(1)))
        {
        }

        var resumed = folder.ReadSession()!;
        await Assert.That(ended).IsEqualTo(new SpsaSession(1, dead, SpsaFixture.PlannedAt, SpsaFixture.LocalTarget, 7, true, 32, 0,
            new SpsaSessionEnd(SpsaFixture.PlannedAt.AddMinutes(5), SpsaStop.Failed, "63 consecutive batches were lost")));
        await Assert.That(logAfterFirst).IsEqualTo("""
            [runner] batch 0 k 1: plus 6-5-5; 8 of 32 pairs
            [out] Leased i-0123456789abcdef0 (c7a.16xlarge, us-east-2a).
            [out] second line
            [err] ssh: connection reset

            """);
        await Assert.That(lines.SequenceEqual(["batch 0 k 1: plus 6-5-5; 8 of 32 pairs",
            "Leased i-0123456789abcdef0 (c7a.16xlarge, us-east-2a).\nsecond line", "ssh: connection reset"])).IsTrue();
        await Assert.That(resumed).IsEqualTo(new SpsaSession(2, dead, SpsaFixture.PlannedAt.AddHours(1), SpsaFixture.RemoteTarget, 63, true, 48,
            logAfterFirst.Length));
    }

    [Test]
    public async Task TheSourceSnapshotIsCopiedIntoTheRunFolder()
    {
        using var sandbox = new RunnerFixture();
        var snapshot = Path.Combine(sandbox.Root, "capture", "candidate");
        RunnerFixture.Write(snapshot, "global.json", "{}");
        RunnerFixture.Write(snapshot, "src/Veloce/Search/Negamax.cs", "search");
        var folder = SpsaFixture.Folder(sandbox);

        folder.ImportSource(snapshot);

        await Assert.That(File.ReadAllText(Path.Combine(folder.SourceRoot, "src", "Veloce", "Search", "Negamax.cs"))).IsEqualTo("search");
        await Assert.That(File.Exists(Path.Combine(folder.SourceRoot, "global.json"))).IsTrue();
        await Assert.That(Directory.Exists(folder.SourceRoot + ".partial")).IsFalse();
    }
}
