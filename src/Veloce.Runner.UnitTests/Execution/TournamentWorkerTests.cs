using System.Diagnostics;
using TUnit.Assertions.Enums;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Execution;

public class TournamentWorkerTests
{
    [Test]
    public async Task ComplianceBeforeSprtAndExactMatchArgumentsAndRawStreams()
    {
        using var sandbox = new RunnerFixture();
        var (files, host, engines, digest) = await SetupAsync(sandbox);
        var plan = new MatchPlan.HeadToHead(new MatchSchedule(TimeControl.Parse("5+0.05"), 271, 4, 3, 16), RunnerFixture.Book(digest),
            SprtBounds.Create(SprtMode.Nonreg, -8, 1));
        var calls = new List<ProcessStartInfo>();
        var output = new[] { new RunLine("Games: 12", false), new RunLine("Warning; Illegal PV move baseline: e2e5", true) };
        var streamed = new List<RunLine>();
        var job = new PreparedJob(RunId.New(), plan, engines);
        var worker = new TournamentWorker(new FakeProcesses
        {
            Stream = (start, line, _) =>
            {
                calls.Add(start);
                if (start.ArgumentList[0] != "--compliance")
                {
                    RunnerFixture.WriteMatch(files, "sprt_h1");
                    foreach (var item in output)
                        line(item);
                }

                return Task.FromResult(RunnerFixture.Success);
            }
        });

        var evidence = await worker.ExecuteAsync(job, host, files, streamed.Add, default);

        var candidate = Path.Combine(engines, "candidate");
        var baseline = Path.Combine(engines, "baseline");
        await Assert.That(calls.Count).IsEqualTo(3);
        await Assert.That(calls.All(start => start.FileName == host.FastchessPath)).IsTrue();
        await Assert.That(calls[0].ArgumentList.SequenceEqual(["--compliance", Path.Combine(candidate, "Veloce.Uci")])).IsTrue();
        await Assert.That(calls[1].ArgumentList.SequenceEqual(["--compliance", Path.Combine(baseline, "Veloce.Uci")])).IsTrue();
        var args = new[]
        {
            "-engine", "name=candidate", $"cmd={Path.Combine(candidate, "Veloce.Uci")}", "proto=uci", $"dir={candidate}", "option.Hash=16", "option.Threads=4",
            "-engine", "name=baseline", $"cmd={Path.Combine(baseline, "Veloce.Uci")}", "proto=uci", $"dir={baseline}", "option.Hash=16", "option.Threads=4",
            "-each", "tc=5+0.05", "-rounds", "271", "-repeat", "-concurrency", "3",
            "-openings", $"file={host.BookPath}", "format=pgn", "order=random", "plies=16",
            "-resign", "movecount=3", "score=1000", "twosided=true", "-maxmoves", "200",
            "-pgnout", $"file={files.Pgn}", "notation=san", "append=false", "min=false", "-autosaveinterval", "0",
            "-config", $"outname={files.Config}", "-events", $"file={files.Events}", "info=false",
            "-tournament", "roundrobin", "-sprt", "elo0=-8", "elo1=1", "alpha=0.05", "beta=0.05", "model=normalized"
        };
        await Assert.That(calls[2].WorkingDirectory).IsEqualTo(files.Root);
        await Assert.That(calls[2].ArgumentList.SequenceEqual(args)).IsTrue();
        await Assert.That(streamed.SequenceEqual(output)).IsTrue();
        await Assert.That(File.ReadLines(files.FastchessLog).SequenceEqual(output.Select(line => line.Text))).IsTrue();
        var receipt = await ReceiptFile.ReadAsync(files, job.Id, default);
        await Assert.That(receipt.Stop).IsEqualTo(WorkerStop.Finished);
        await Assert.That(File.Exists(files.Status + ".partial")).IsFalse();
        await ReceiptFile.VerifyArtifactsAsync(new ExecutionEvidence(files, receipt), default);
        await File.AppendAllTextAsync(files.Pgn, "changed");
        await Assert.That(async () => await ReceiptFile.VerifyArtifactsAsync(evidence, default)).Throws<RunnerException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FailedOrCanceledComplianceDoesNotLaunchOthersOrMatch(bool canceled)
    {
        using var sandbox = new RunnerFixture();
        var (files, host, engines, digest) = await SetupAsync(sandbox);
        var plan = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), RunnerFixture.Book(digest), SprtBounds.Create(SprtMode.Gain));
        var calls = new List<string>();
        var worker = new TournamentWorker(new FakeProcesses
        {
            Stream = (start, _, _) =>
            {
                calls.Add(start.ArgumentList[0]);
                return Task.FromResult(new ChildExit(canceled ? null : 1, null, canceled));
            }
        });

        var evidence = await worker.ExecuteAsync(new PreparedJob(RunId.New(), plan, engines), host, files, _ => { }, default);

        await Assert.That(calls.SequenceEqual(["--compliance"])).IsTrue();
        await Assert.That(evidence.Receipt.Stop).IsEqualTo(canceled ? WorkerStop.Canceled : WorkerStop.Failed);
        await Assert.That(evidence.Receipt.Stages.Single().EngineName).IsEqualTo("candidate");
        await Assert.That(File.Exists(files.FastchessLog)).IsFalse();
    }

    [Test]
    [Arguments("completed", "normal", "", 0, true)]
    [Arguments("sprt_h1", "normal", "", 0, false)]
    [Arguments("completed", "Illegal MOVE", "", 0, false)]
    [Arguments("completed", "normal", "Warning; Illegal PV move - move e4e2 from Veloce", 0, false)]
    [Arguments("completed", "normal", "Warning; Illegal PV move - move g8f7 from First, Rated", 0, true)]
    [Arguments("completed", "time forfeit", "", 0, true)]
    [Arguments("completed", "normal", "Warning; Illegal PV move without engine attribution", 0, false)]
    [Arguments("completed", "normal", "", 1, false)]
    public async Task GauntletPreservesEngineOptionsAndOnlyRatesAValidCompletedMatch(string reason, string termination, string rawLog,
        int fastchessCode, bool rated)
    {
        using var sandbox = new RunnerFixture();
        var (files, host, engines, digest) = await SetupAsync(sandbox);
        var plan = RunnerFixture.Gauntlet(RunnerFixture.Book(digest), 4, AnchorMode.Loose);
        var calls = new List<ProcessStartInfo>();
        var worker = new TournamentWorker(new FakeProcesses
        {
            Stream = (start, line, _) =>
            {
                calls.Add(start);
                if (start.FileName == host.OrdoPath)
                {
                    RunnerFixture.WriteRatings(files);
                }
                else if (start.ArgumentList[0] != "--compliance")
                {
                    RunnerFixture.WriteMatch(files, reason, termination);
                    line(new RunLine(rawLog, true));
                    return Task.FromResult(new ChildExit(fastchessCode, null, false));
                }

                return Task.FromResult(RunnerFixture.Success);
            }
        });

        var evidence = await worker.ExecuteAsync(new PreparedJob(RunId.New(), plan, engines), host, files, _ => { }, default);
        var veloce = Path.Combine(engines, "candidate");
        var first = Path.Combine(host.OpponentsDirectory!, "first");
        var second = Path.Combine(host.OpponentsDirectory!, "second");
        string[] engineArgs = ["-engine", "name=Veloce", $"cmd={Path.Combine(veloce, "Veloce.Uci")}", "proto=uci", $"dir={veloce}", "option.Hash=16", "option.Threads=4",
            "-engine", "name=First, Rated", $"cmd={Path.Combine(first, "first")}", "proto=uci", $"dir={first}", "option.Own Book=book with spaces.bin", "option.Threads=2",
            "-engine", "name=Second Rated", $"cmd={Path.Combine(second, "second")}", "proto=uci", $"dir={second}", "option.Hash=16", "option.Threads=4"];
        await Assert.That(calls.Take(3).All(start => start.ArgumentList[0] == "--compliance")).IsTrue();
        await Assert.That(calls[3].ArgumentList.Take(engineArgs.Length).SequenceEqual(engineArgs)).IsTrue();
        await Assert.That(calls[3].ArgumentList.Skip(engineArgs.Length).All(arg => !arg.StartsWith("option.", StringComparison.Ordinal))).IsTrue();
        await Assert.That(calls[3].ArgumentList.TakeLast(4).SequenceEqual(["-tournament", "gauntlet", "-seeds", "1"])).IsTrue();
        await Assert.That(calls[3].ArgumentList.Contains("-sprt")).IsFalse();
        await Assert.That(calls.Count).IsEqualTo(rated ? 5 : 4);
        await Assert.That(evidence.Receipt.Stop).IsEqualTo(rated ? WorkerStop.Finished : WorkerStop.Failed);
        await Assert.That(File.Exists(files.Anchors)).IsEqualTo(rated);
        if (rated)
        {
            await Assert.That(calls[4].FileName).IsEqualTo(host.OrdoPath);
            await Assert.That(calls[4].ArgumentList.SequenceEqual(["-q", "-G", "-M", "-p", files.Pgn, "-y", files.Anchors, "-W", "-D", "-s", "1000", "-F", "95", "-n", "8", "-o", files.RatingsText, "-c", files.RatingsCsv])).IsTrue();
            await Assert.That(File.ReadLines(files.Anchors).SequenceEqual(["\"First, Rated\",1800,20", "\"Second Rated\",2100,30"])).IsTrue();
            await ReceiptFile.VerifyArtifactsAsync(evidence, default);
        }
    }

    [Test]
    public async Task CompactsVerboseMoveEventsBeforeHashingReceipt()
    {
        using var sandbox = new RunnerFixture();
        var (files, host, engines, digest) = await SetupAsync(sandbox);
        var plan = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), RunnerFixture.Book(digest), SprtBounds.Create(SprtMode.Gain));
        var worker = new TournamentWorker(new FakeProcesses
        {
            Stream = (start, _, _) =>
            {
                if (start.ArgumentList[0] != "--compliance")
                {
                    RunnerFixture.WriteMatch(files, "sprt_h1");
                    File.WriteAllLines(files.Events, [
                        "{\"event\":\"tournament_started\",\"schema\":1,\"concurrency\":2}",
                        "{\"event\":\"game_started\",\"game\":1}",
                        "{\"event\":\"thinking\",\"game\":1}",
                        "{\"event\":\"move\",\"game\":1,\"ply\":17}",
                        "{\"event\":\"game_finished\",\"game\":1,\"result\":\"1-0\"}",
                        "{\"event\":\"game_aborted\",\"game\":2,\"reason\":\"sprt\"}",
                        "{\"event\":\"tournament_finished\",\"reason\":\"sprt_h1\"}"
                    ]);
                }

                return Task.FromResult(RunnerFixture.Success);
            }
        });

        var evidence = await worker.ExecuteAsync(new PreparedJob(RunId.New(), plan, engines), host, files, _ => { }, default);

        var lines = await File.ReadAllLinesAsync(files.Events);
        await Assert.That(lines.SequenceEqual([
            "{\"event\":\"tournament_started\",\"schema\":1,\"concurrency\":2}",
            "{\"event\":\"game_finished\",\"game\":1,\"result\":\"1-0\"}",
            "{\"event\":\"game_aborted\",\"game\":2,\"reason\":\"sprt\"}",
            "{\"event\":\"tournament_finished\",\"reason\":\"sprt_h1\"}"
        ])).IsTrue();
        await Assert.That(File.Exists(files.Events + ".compact")).IsFalse();
        await ReceiptFile.VerifyArtifactsAsync(evidence, default);
        await Assert.That(await MatchEvidence.ParseEventsFileAsync(files.Events, default)).IsEqualTo(new EventSummary(2, FinishReason.SprtH1));
    }

    [Test]
    public async Task EpdBookOpensAsEpdWithoutAPlyLimit()
    {
        using var sandbox = new RunnerFixture();
        var (files, host, _, digest) = await SetupAsync(sandbox);
        var plan = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), new OpeningBook.Epd("UHO_Lichess_4852_v1.epd", digest),
            SprtBounds.Create(SprtMode.Gain));

        var args = TournamentWorker.BuildFastchessStartInfo(plan, [], host, files).ArgumentList;

        var openings = args.IndexOf("-openings");
        await Assert.That(args.Skip(openings).Take(5).SequenceEqual(["-openings", $"file={host.BookPath}", "format=epd", "order=random", "-resign"])).IsTrue();
        await Assert.That(args.Any(arg => arg.StartsWith("plies=", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task FixedMatchPlaysRoundRobinWithoutAnSprtStop()
    {
        using var sandbox = new RunnerFixture();
        var (files, host, _, digest) = await SetupAsync(sandbox);
        var plan = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), RunnerFixture.Book(digest), Sprt: null);

        var args = TournamentWorker.BuildFastchessStartInfo(plan, [], host, files).ArgumentList;

        await Assert.That(args.TakeLast(2).SequenceEqual(["-tournament", "roundrobin"])).IsTrue();
        await Assert.That(args.Contains("-sprt")).IsFalse();
    }

    [Test]
    public async Task APonderMatchRunsEachVeloceBehindTheRunnerProxyAndChecksComplianceOnTheRawEngine()
    {
        using var sandbox = new RunnerFixture();
        var (files, host, engines, digest) = await SetupAsync(sandbox);
        var plan = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), RunnerFixture.Book(digest), Sprt: null, Ponder: true);
        var calls = new List<ProcessStartInfo>();
        var worker = new TournamentWorker(new FakeProcesses
        {
            Stream = (start, _, _) =>
            {
                calls.Add(start);
                return Task.FromResult(RunnerFixture.Success);
            }
        });

        var evidence = await worker.ExecuteAsync(new PreparedJob(RunId.New(), plan, engines), host, files, _ => { }, default);

        var candidate = Path.Combine(engines, "candidate");
        var baseline = Path.Combine(engines, "baseline");
        string[] engineArgs =
        [
            "-engine", "name=candidate", $"cmd={host.RunnerPath}", $"args=__ponder \"{Path.Combine(candidate, "Veloce.Uci")}\"", "proto=uci",
            $"dir={candidate}", "option.Hash=16", "option.Threads=1", "option.Ponder=true",
            "-engine", "name=baseline", $"cmd={host.RunnerPath}", $"args=__ponder \"{Path.Combine(baseline, "Veloce.Uci")}\"", "proto=uci",
            $"dir={baseline}", "option.Hash=16", "option.Threads=1", "option.Ponder=true",
            "-each"
        ];
        await Assert.That(evidence.Receipt.Stop).IsEqualTo(WorkerStop.Finished);
        await Assert.That(calls[0].ArgumentList.SequenceEqual(["--compliance", Path.Combine(candidate, "Veloce.Uci")])).IsTrue();
        await Assert.That(calls[1].ArgumentList.SequenceEqual(["--compliance", Path.Combine(baseline, "Veloce.Uci")])).IsTrue();
        await Assert.That(calls[2].ArgumentList.Take(engineArgs.Length)).IsEquivalentTo(engineArgs, CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(false, "does not match the pinned SHA-256 of 8moves_v3.pgn")]
    [Arguments(true, "8moves_v3.pgn is not on this host")]
    public async Task WrongOrMissingBookStopsBeforeStartingAnyChild(bool missing, string diagnostic)
    {
        using var sandbox = new RunnerFixture();
        var (files, host, engines, _) = await SetupAsync(sandbox);
        var plan = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), RunnerFixture.Book(new string('b', 64)), SprtBounds.Create(SprtMode.Gain));
        var worker = new TournamentWorker(new FakeProcesses());
        if (missing)
            host = host with { BookPath = Path.Combine(sandbox.Root, "absent", "8moves_v3.pgn") };

        var evidence = await worker.ExecuteAsync(new PreparedJob(RunId.New(), plan, engines), host, files, _ => { }, default);

        await Assert.That(evidence.Receipt.Stop).IsEqualTo(WorkerStop.Failed);
        await Assert.That(evidence.Receipt.Stages.IsEmpty).IsTrue();
        await Assert.That(evidence.Receipt.Diagnostic).Contains(diagnostic);
    }

    private static async Task<(EvidenceFiles Files, WorkerEnvironment Host, string Engines, string BookHash)> SetupAsync(RunnerFixture sandbox)
    {
        var book = RunnerFixture.Write(sandbox.Root, "frozen book.pgn", "book");
        var engines = Path.Combine(sandbox.Root, "published engines");
        var opponents = Path.Combine(sandbox.Root, "rated opponents");
        RunnerFixture.Write(engines, "candidate/Veloce.Uci", "fake apphost");
        RunnerFixture.Write(engines, "baseline/Veloce.Uci", "fake apphost");
        RunnerFixture.Write(opponents, "first/first", "fake apphost");
        RunnerFixture.Write(opponents, "second/second", "fake apphost");
        var files = new EvidenceFiles(Directory.CreateDirectory(Path.Combine(sandbox.Root, "result evidence")).FullName);
        var host = new WorkerEnvironment("fastchess", "runner", "ordo", book, opponents, "linux-x64", 8);
        return (files, host, engines, await EngineSources.Sha256Async(book, default));
    }
}
