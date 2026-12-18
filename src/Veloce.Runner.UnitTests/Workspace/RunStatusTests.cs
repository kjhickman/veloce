using System.Diagnostics;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Providers.Aws;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Workspace;

public class RunStatusTests
{
    private static readonly RunId Id = RunId.Parse("20261210-171204-5be1a9c2");
    private static readonly DateTimeOffset PlannedAt = new(2026, 12, 10, 17, 12, 4, TimeSpan.Zero);
    private static readonly DateTimeOffset GamesStartedAt = PlannedAt.AddMinutes(2);
    private static readonly DateTimeOffset Now = GamesStartedAt.AddMinutes(10);
    private static readonly string[] Publish = ["[out]   Determining projects to restore...", "[out]   Veloce.Uci -> /tmp/engines/candidate/"];
    private const string Leased = "[out] Leased i-0a6e8aadfb7052cb7 (c7a.16xlarge, us-east-2a). Watchdog deadline 2026-12-10T21:14:00.0000000+00:00. Estimated compute cost at that deadline: $13.14.";
    private const string Terminated = "[out] Terminated i-0a6e8aadfb7052cb7.";

    [Test]
    public async Task ALiveRemoteSprtShowsProgressPaceAndWhereToFollowIt()
    {
        using var sandbox = new RunnerFixture();
        var plan = SprtPlan(RunnerProcess.Current(), PlannedAt);
        var folder = WriteRun(sandbox, "sprt", plan, [.. Playing(2807)], finalized: false, Now.AddSeconds(-1));

        var status = await ReadAsync(sandbox, Id);

        await Assert.That(string.Join('\n', status.Render(Now))).IsEqualTo($"""
            sprt 20261210-171204-5be1a9c2: playing (runner pid {Environment.ProcessId}, last output 1s ago)
              target:   remote aws:us-east-2:c7a.16xlarge, 64 cores, lease limit 4h 00m
              settings: tc 5+0.05, 1 thread, 16 MB hash, concurrency 63, UHO_Lichess_4852_v1.epd
              games:    2807 of 20000 (14.0%)
              elo:      -4.58 +/- 7.50, nElo: -7.86 +/- 12.86
              llr:      -2.12 (-72.1%) (-2.94, 2.94) [0.00, 10.00]
              eta:      1h 01m at 281 games/min, to the game cap (an SPRT can stop sooner)
              folder:   {folder}
              follow:   tail -f {folder}/run.log.partial
            """);
    }

    [Test]
    public async Task ARemoteRunWarnsWhenItsPaceOutrunsTheLease()
    {
        using var sandbox = new RunnerFixture();
        WriteRun(sandbox, "sprt", SprtPlan(RunnerProcess.Current(), GamesStartedAt.AddHours(-3).AddMinutes(-40)), [.. Playing(2807)],
            finalized: false, Now);

        var lines = (await ReadAsync(sandbox, Id)).Render(Now);

        await Assert.That(lines.Contains("  warning:  at this pace the lease ends before the game cap")).IsTrue();
    }

    [Test]
    public async Task BeforeTheFirstGameALiveRunIsPreparing()
    {
        using var sandbox = new RunnerFixture();
        WriteRun(sandbox, "sprt", SprtPlan(RunnerProcess.Current(), PlannedAt), ["[runner] Results: somewhere", .. Publish, Leased],
            finalized: false, Now.AddSeconds(-4));

        var lines = (await ReadAsync(sandbox, Id)).Render(Now);

        await Assert.That(lines[0]).IsEqualTo($"sprt {Id}: preparing (runner pid {Environment.ProcessId}, last output 4s ago)");
        await Assert.That(lines.Contains("  games:    0 of 20000 (0.0%)")).IsTrue();
        await Assert.That(lines.Any(line => line.StartsWith("  eta:", StringComparison.Ordinal))).IsFalse();
        await Assert.That(lines.Any(line => line.StartsWith("  warning:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments("SPRT result: H0 accepted", "finished: SPRT result: H0 accepted")]
    [Arguments("[runner] SPRT failed: Fastchess stopped with reason Error.", "failed: Fastchess stopped with reason Error.")]
    [Arguments("[runner] SPRT failed: Git command failed: fatal: bad object\n[runner] hint: run git fsck", "failed: Git command failed: fatal: bad object")]
    [Arguments("[out] SPRT result: H1 accepted", "finished: no SPRT decision before the round limit")]
    public async Task AFinalizedLogDecidesEvenWhileTheRunnerIsStillAlive(string ending, string headline)
    {
        using var sandbox = new RunnerFixture();
        var folder = WriteRun(sandbox, "sprt", SprtPlan(RunnerProcess.Current(), PlannedAt), [.. Playing(40), Terminated, .. ending.Split('\n')],
            finalized: true, Now);

        var lines = (await ReadAsync(sandbox, Id)).Render(Now);

        await Assert.That(lines[0]).IsEqualTo($"sprt {Id}: {headline}");
        await Assert.That(lines[^1]).IsEqualTo($"  follow:   tail -f {folder}/run.log");
        await Assert.That(lines.Any(line => line.StartsWith("  eta:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task AFinishedGauntletReportsTheVeloceRating()
    {
        using var sandbox = new RunnerFixture();
        var folder = WriteRun(sandbox, "gauntlet", null, ["CCRL Elo gauntlet", "[out] Started game 1 of 10 (Veloce vs Stash 19.0 64-bit)",
            "[out] Finished game 1 (Veloce vs Stash 19.0 64-bit): 0-1 {Black mates}"], finalized: true, Now);
        RunnerFixture.WriteRatings(new EvidenceFiles(folder));

        var lines = (await ReadAsync(sandbox, Id)).Render(Now);

        await Assert.That(lines[0]).IsEqualTo($"gauntlet {Id}: finished: Veloce 1934.5 +/- 12.5");
        await Assert.That(lines.Contains("  games:    1 of 10 (10.0%)")).IsTrue();
    }

    [Test]
    [Arguments(null, "stopped: runner exited without a result")]
    [Arguments("Canceled", "stopped: canceled")]
    [Arguments("Failed", "stopped: the worker failed and the runner exited before finalizing")]
    public async Task ARunWhoseRunnerDiedIsStoppedAndWarnsAboutALeasedMachine(string? stop, string headline)
    {
        using var sandbox = new RunnerFixture();
        var folder = WriteRun(sandbox, "sprt", SprtPlan(await ExitedProcessAsync(), PlannedAt), [.. Playing(12)], finalized: false, Now);
        if (stop is not null)
            await ReceiptFile.WriteAsync(new EvidenceFiles(folder), new WorkerReceipt(1, Id.Value, Enum.Parse<WorkerStop>(stop), [], [], null), default);

        var lines = (await ReadAsync(sandbox, Id)).Render(Now);

        await Assert.That(lines[0]).IsEqualTo($"sprt {Id}: {headline}");
        await Assert.That(lines.Contains("  warning:  the remote machine may still be running; check just remote status")).IsTrue();
        await Assert.That(lines.Any(line => line.StartsWith("  eta:", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments("missing")]
    [Arguments("corrupt")]
    public async Task ARunWithoutAReadablePlanIsUnknownButStillShowsItsLog(string plan)
    {
        using var sandbox = new RunnerFixture();
        var folder = WriteRun(sandbox, "gauntlet", null,
            ["CCRL Elo gauntlet", .. Publish, Leased, "[out] Started game 2 of 1200 (Stash 19.0 64-bit vs Veloce)",
                "[out] Finished game 1 (Veloce vs Weiss 0.10 64-bit): 1/2-1/2 {Draw by adjudication}", "[out] Elo: 190.85 +/- 0.00, nElo: inf +/- -nan", Terminated],
            finalized: false, Now.AddDays(-2).AddHours(-1));
        if (plan == "corrupt")
            File.WriteAllText(Path.Combine(folder, LaunchPlan.FileName), "{\"schemaVersion\":1,");

        var lines = (await ReadAsync(sandbox, Id)).Render(Now);

        await Assert.That(string.Join('\n', lines)).IsEqualTo($"""
            gauntlet 20261210-171204-5be1a9c2: unknown: no plan.json (run predates launch plans), last output 2d 1h ago
              target:   unknown
              settings: unknown
              games:    1 of 1200 (0.1%)
              elo:      190.85 +/- 0.00, nElo: inf +/- -nan
              folder:   {folder}
              follow:   tail -f {folder}/run.log.partial
            """);
    }

    [Test]
    public async Task StatusPicksTheNewestRunAcrossKindsAndFindsAnyRunById()
    {
        using var sandbox = new RunnerFixture();
        var results = Path.Combine(sandbox.Root, "artifacts", "results");
        await Assert.That(async () => await ReadAsync(sandbox, null)).Throws<RunnerException>();
        Directory.CreateDirectory(Path.Combine(results, "match", "zz-not-a-run"));
        Directory.CreateDirectory(Path.Combine(results, "issue86", "20261231-000000-00000000"));
        RunnerFixture.Write(results, "sprt/20261231-000000-00000000.pgn", "not a folder");
        foreach (var (kind, id) in new[] { ("sprt", "20261210-090000-00000001"), ("match", "20261210-100000-00000002"), ("gauntlet", "20261209-000000-00000003") })
            Directory.CreateDirectory(Path.Combine(results, kind, id));

        var newest = await ReadAsync(sandbox, null);
        var gauntlet = await ReadAsync(sandbox, RunId.Parse("20261209-000000-00000003"));

        await Assert.That(newest.Render(Now)[0]).IsEqualTo("match 20261210-100000-00000002: unknown: no plan.json (run predates launch plans), no output yet");
        await Assert.That(gauntlet.Folder).IsEqualTo(Path.Combine(results, "gauntlet", "20261209-000000-00000003"));
        await Assert.That(async () => await ReadAsync(sandbox, RunId.Parse("20261210-171204-5be1a9c2"))).Throws<RunnerException>();
    }

    [Test]
    public async Task StatusReadsTheWholeLogWhileTheRunnerRenamesItToFinalize()
    {
        using var sandbox = new RunnerFixture();
        var folder = WriteRun(sandbox, "sprt", null, [.. Playing(3), "SPRT result: H1 accepted"], finalized: false, Now);
        var files = new EvidenceFiles(folder);

        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (File.Exists(files.RunLog))
                File.Move(files.RunLog, files.RunLog + ".partial");
            var rename = Task.Run(() => File.Move(files.RunLog + ".partial", files.RunLog));
            var status = await ReadAsync(sandbox, Id);
            await rename;

            await Assert.That(status.Log.GamesFinished).IsEqualTo(3);
            await Assert.That(status.State is RunState.Finished or RunState.Unknown).IsTrue();
            await Assert.That(status.LogPath == files.RunLog).IsEqualTo(status.State is RunState.Finished);
        }
    }

    [Test]
    public async Task ARunnerThatFinalizesAndExitsWhileStatusReadsItIsFinished()
    {
        Skip.When(OperatingSystem.IsWindows(), "This fixture uses a POSIX FIFO.");
        using var sandbox = new RunnerFixture();
        using var runner = Process.Start(new ProcessStartInfo("sleep", ["60"]))!;
        var plan = SprtPlan(new RunnerProcess(runner.Id, new DateTimeOffset(runner.StartTime).ToUniversalTime()), PlannedAt);
        var folder = WriteRun(sandbox, "sprt", plan, [.. Playing(3), "SPRT result: H1 accepted"], finalized: false, Now);
        var files = new EvidenceFiles(folder);
        var planPath = Path.Combine(folder, LaunchPlan.FileName);
        var planJson = await File.ReadAllBytesAsync(planPath);
        File.Delete(planPath);
        var mkfifo = await new ChildProcesses().CaptureAsync(new ProcessStartInfo("mkfifo", [planPath]), default);
        await Assert.That(mkfifo.Exit).IsEqualTo(RunnerFixture.Success);
        var finalizeAndExitOnceStatusOpensThePlan = Task.Factory.StartNew(() =>
        {
            using var fifo = new FileStream(planPath, FileMode.Open, FileAccess.Write, FileShare.Read, bufferSize: 0);
            fifo.Write(planJson);
            File.Move(files.RunLog + ".partial", files.RunLog);
            runner.Kill();
            runner.WaitForExit();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        var status = await ReadAsync(sandbox, Id);
        await finalizeAndExitOnceStatusOpensThePlan;

        await Assert.That(status.Render(Now)[0]).IsEqualTo($"sprt {Id}: finished: SPRT result: H1 accepted");
    }

    private static async Task<RunStatus> ReadAsync(RunnerFixture sandbox, RunId? id) => (RunStatus)await
        new ResultStore(new FixedClock(Now)).ReadStatusAsync(new Repository(sandbox.Root, sandbox.Root), id, default);

    private static IEnumerable<string> Playing(int finished)
    {
        yield return "[runner] Results: somewhere";
        foreach (var line in Publish)
            yield return line;
        yield return Leased;
        yield return "[out] Step 1: Start the engine...";
        yield return $"[runner] {RunLog.GamesStartedAt(GamesStartedAt)}";
        yield return "[out] Started game 1 of 20000 (candidate vs baseline)";
        yield return "[out] Elo: -inf +/- nan, nElo: -inf +/- nan";
        for (var game = 1; game <= finished; game++)
            yield return string.Create(CultureInfo.InvariantCulture, $"[out] Finished game {game} (candidate vs baseline): 1/2-1/2 {{Draw by 3-fold repetition}}");
        yield return "[out] Results of candidate vs baseline (5+0.05, 1t, 16MB, UHO_Lichess_4852_v1.epd):";
        yield return "[out] Elo: -4.58 +/- 7.50, nElo: -7.86 +/- 12.86";
        yield return "[out] Games: 2804, Wins: 573, Losses: 610, Draws: 1621, Points: 1383.5 (49.34 %)";
        yield return "[out] LLR: -2.12 (-72.1%) (-2.94, 2.94) [0.00, 10.00]";
        yield return "[out] Started game 2866 of 20000 (baseline vs candidate)";
    }

    private static LaunchPlan SprtPlan(RunnerProcess runner, DateTimeOffset plannedAt) => LaunchPlan.Create(Id, plannedAt, runner,
        new MatchPlan.HeadToHead(new MatchSchedule(TimeControl.Parse("5+0.05"), 10000, 1, 63, 16), OpeningBooks.UhoLichess.Book,
            SprtBounds.Create(SprtMode.Gain)),
        new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.Default, null)), "aws:us-east-2:c7a.16xlarge", 64,
        concurrencyAuto: true, new LaunchSource(new string('c', 40), new string('d', 40)), dirty: true,
        new LaunchSource(new string('e', 40), new string('f', 40)), [], []);

    private static string WriteRun(RunnerFixture sandbox, string kind, LaunchPlan? plan, string[] lines, bool finalized, DateTimeOffset lastWrite)
    {
        var folder = Directory.CreateDirectory(Path.Combine(sandbox.Root, "artifacts", "results", kind, Id.Value)).FullName;
        plan?.Write(folder);
        var log = new EvidenceFiles(folder).RunLog + (finalized ? "" : ".partial");
        File.WriteAllLines(log, plan is null ? lines : [.. plan.Render(), .. lines]);
        File.SetLastWriteTimeUtc(log, lastWrite.UtcDateTime);
        return folder;
    }

    private static async Task<RunnerProcess> ExitedProcessAsync()
    {
        using var process = Process.Start(new ProcessStartInfo("true"))!;
        await process.WaitForExitAsync();
        return new RunnerProcess(process.Id, PlannedAt);
    }
}
