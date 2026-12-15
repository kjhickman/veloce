using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Remote;

public class RemoteJobProtocolTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task BundleContainsOnlyPortableJobAndPublishedFiles(bool gauntlet)
    {
        using var sandbox = new RunnerFixture();
        var (job, _, _) = await PrepareAsync(sandbox, gauntlet);
        RunnerFixture.Write(job.EngineDirectory, "candidate/assets/material.bin", "data");
        using var bundle = await RemoteJobProtocol.PackAsync(job, default);
        var path = bundle.Path;
        using var compressed = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var tar = new TarReader(compressed);
        var entries = new Dictionary<string, UnixFileMode>(StringComparer.Ordinal);
        string? json = null;
        while (tar.GetNextEntry() is { } entry)
        {
            entries.Add(entry.Name, entry.Mode);
            if (entry.Name == "job.json")
                json = await new StreamReader(entry.DataStream!).ReadToEndAsync();
        }

        await Assert.That(Path.GetFileName(path)).IsEqualTo($"{job.Id}.bundle.tar.gz");
        await Assert.That(entries["engines/candidate/Veloce.Uci"]).IsEqualTo((UnixFileMode)0x1ed);
        await Assert.That(entries["engines/candidate/assets/material.bin"]).IsEqualTo((UnixFileMode)0x1a4);
        await Assert.That(entries.ContainsKey("engines/baseline/Veloce.Uci")).IsEqualTo(!gauntlet);
        await Assert.That(entries.Keys.All(name => name == "job.json" || name.StartsWith("engines/", StringComparison.Ordinal))).IsTrue();
        await Assert.That(json!.Contains(sandbox.Root, StringComparison.Ordinal)).IsFalse();
        await Assert.That(json.Contains("/bin/sh", StringComparison.Ordinal)).IsFalse();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        await Assert.That(root.GetProperty("protocolVersion").GetInt32()).IsEqualTo(3);
        await Assert.That(root.GetProperty("rulesVersion").GetInt32()).IsEqualTo(MatchPlan.RulesVersion);
        await Assert.That(root.GetProperty("runId").GetString()).IsEqualTo(job.Id.Value);
        await Assert.That(root.GetProperty("book").GetString()).IsEqualTo("8moves_v3.pgn:16:" + job.Match.Book.Sha256);
        await Assert.That(root.GetProperty("schedule").GetProperty("timeControl").GetString()).IsEqualTo("5+0.05");
        await Assert.That(root.GetProperty("schedule").GetProperty("hashMegabytes").GetInt32()).IsEqualTo(16);
        await Assert.That(root.GetProperty("kind").GetString()).IsEqualTo(gauntlet ? "gauntlet" : "headToHead");
        await Assert.That(root.TryGetProperty(gauntlet ? "sprt" : "gauntlet", out _)).IsFalse();
    }

    [Test]
    [Arguments("link")]
    [Arguments("traversal")]
    public async Task BundleRejectsSymbolicLinksAndAmbiguousPaths(string entry)
    {
        if (OperatingSystem.IsWindows())
            return;

        using var sandbox = new RunnerFixture();
        var (job, _, _) = await PrepareAsync(sandbox, false);
        if (entry == "link")
            File.CreateSymbolicLink(Path.Combine(job.EngineDirectory, "candidate", "link"), "/not-in-the-bundle");
        else
            RunnerFixture.Write(job.EngineDirectory, "candidate/..\\escape", "data");

        await Assert.That(async () => await RemoteJobProtocol.PackAsync(job, default)).Throws<RunnerException>();
    }

    [Test]
    [Arguments(false, "finished", 0)]
    [Arguments(true, "finished", 0)]
    [Arguments(false, "compliance", 19)]
    [Arguments(true, "fastchess", 27)]
    [Arguments(true, "ordo", 33)]
    [Arguments(false, "canceled", 130)]
    public async Task RunsSharedWorkerAndReturnsReceiptExit(bool gauntlet, string stopAt, int expectedCode)
    {
        using var sandbox = new RunnerFixture();
        var (job, work, image) = await PrepareAsync(sandbox, gauntlet);
        var files = await StageAsync(job, work);
        if (gauntlet)
            await EditAsync(files, node => node["gauntlet"]!["opponents"]![0]!["rating"] = 1912.5m);

        var calls = new List<ProcessStartInfo>();
        var output = new List<RunLine>();
        var protocol = new RemoteJobProtocol(new TournamentWorker(new FakeProcesses
        {
            Stream = (start, line, _) =>
            {
                calls.Add(start);
                if (start.ArgumentList[0] == "--compliance")
                {
                    if (stopAt == "compliance")
                        return Task.FromResult(new ChildExit(19, null, false));
                    if (stopAt == "canceled")
                        return Task.FromResult(new ChildExit(null, "SIGINT", true));
                }
                else if (start.FileName == "image-ordo")
                {
                    if (stopAt == "ordo")
                        return Task.FromResult(new ChildExit(33, null, false));
                    RunnerFixture.WriteRatings(files);
                }
                else
                {
                    line(new RunLine("attached output", false));
                    if (stopAt == "fastchess")
                        return Task.FromResult(new ChildExit(27, null, false));
                    RunnerFixture.WriteMatch(files, gauntlet ? "completed" : "sprt_h1");
                }

                return Task.FromResult(RunnerFixture.Success);
            }
        }), work, image, "image-fastchess", "image-ordo");

        var code = await protocol.ExecuteAsync(job.Id, output.Add, default);

        await Assert.That(code).IsEqualTo(expectedCode);
        var receipt = await ReceiptFile.ReadAsync(files, job.Id, default);
        await Assert.That(receipt.Stop).IsEqualTo(expectedCode switch { 0 => WorkerStop.Finished, 130 => WorkerStop.Canceled, _ => WorkerStop.Failed });
        await Assert.That(File.Exists(files.Status + ".partial")).IsFalse();
        await Assert.That(calls[0].FileName).IsEqualTo("image-fastchess");
        await Assert.That(calls[0].ArgumentList[1]).IsEqualTo(Path.Combine(files.Root, "engines", "candidate", "Veloce.Uci"));
        if (expectedCode is not (0 or 130))
            await Assert.That(receipt.Stages.Last().Exit.Code).IsEqualTo(expectedCode);
        if (expectedCode == 0)
        {
            await ReceiptFile.VerifyArtifactsAsync(new ExecutionEvidence(files, receipt), default);
            await Assert.That(output.Single().Text).IsEqualTo("attached output");
            if (gauntlet)
            {
                await Assert.That(calls[1].ArgumentList[1]).IsEqualTo(Path.Combine(image, "engines", "first", "first"));
                await Assert.That(calls.Last().FileName).IsEqualTo("image-ordo");
                await Assert.That(await File.ReadAllTextAsync(files.Anchors)).Contains("\"First, Rated\",1912.5");
            }
            else
            {
                await Assert.That(calls[1].ArgumentList[1]).IsEqualTo(Path.Combine(files.Root, "engines", "baseline", "Veloce.Uci"));
            }
        }
    }

    [Test]
    public async Task FixedMatchCrossesTheWireWithoutAnSprtAndPlaysTheBaseline()
    {
        using var sandbox = new RunnerFixture();
        var (sprtJob, work, image) = await PrepareAsync(sandbox, false);
        var job = sprtJob with { Match = new MatchPlan.HeadToHead(sprtJob.Match.Schedule, sprtJob.Match.Book, Sprt: null) };
        var files = await StageAsync(job, work);
        using (var document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(files.Root, "job.json"))))
        {
            await Assert.That(document.RootElement.GetProperty("kind").GetString()).IsEqualTo("headToHead");
            await Assert.That(document.RootElement.TryGetProperty("sprt", out _)).IsFalse();
            await Assert.That(document.RootElement.TryGetProperty("ponder", out _)).IsFalse();
        }

        var calls = new List<ProcessStartInfo>();
        var protocol = new RemoteJobProtocol(new TournamentWorker(new FakeProcesses
        {
            Stream = (start, _, _) =>
            {
                calls.Add(start);
                if (start.ArgumentList[0] != "--compliance")
                    RunnerFixture.WriteMatch(files, "completed");
                return Task.FromResult(RunnerFixture.Success);
            }
        }), work, image, "image-fastchess", "image-ordo");

        await Assert.That(await protocol.ExecuteAsync(job.Id, _ => { }, default)).IsEqualTo(0);
        await Assert.That(calls.Count).IsEqualTo(3);
        await Assert.That(calls[1].ArgumentList[1]).IsEqualTo(Path.Combine(files.Root, "engines", "baseline", "Veloce.Uci"));
        await Assert.That(calls[2].ArgumentList.TakeLast(2).SequenceEqual(["-tournament", "roundrobin"])).IsTrue();
    }

    [Test]
    public async Task APonderMatchCrossesTheWireAndRunsEachEngineBehindTheImageRunner()
    {
        using var sandbox = new RunnerFixture();
        var (sprtJob, work, image) = await PrepareAsync(sandbox, false);
        var job = sprtJob with { Match = new MatchPlan.HeadToHead(sprtJob.Match.Schedule, sprtJob.Match.Book, Sprt: null, Ponder: true) };
        var files = await StageAsync(job, work);
        var calls = new List<ProcessStartInfo>();
        var protocol = new RemoteJobProtocol(new TournamentWorker(new FakeProcesses
        {
            Stream = (start, _, _) =>
            {
                calls.Add(start);
                if (start.ArgumentList[0] != "--compliance")
                    RunnerFixture.WriteMatch(files, "completed");
                return Task.FromResult(RunnerFixture.Success);
            }
        }), work, image, "image-fastchess", "image-ordo", "image-runner");

        await Assert.That(await protocol.ExecuteAsync(job.Id, _ => { }, default)).IsEqualTo(0);

        var candidate = Path.Combine(files.Root, "engines", "candidate", "Veloce.Uci");
        await Assert.That(calls[0].ArgumentList.SequenceEqual(["--compliance", candidate])).IsTrue();
        await Assert.That(calls[2].ArgumentList.Take(4).SequenceEqual(["-engine", "name=candidate", "cmd=image-runner", $"args=__ponder \"{candidate}\""])).IsTrue();
        await Assert.That(calls[2].ArgumentList.Count(argument => argument == "option.Ponder=true")).IsEqualTo(2);
    }

    [Test]
    [Arguments("protocolVersion", "Rebuild")]
    [Arguments("rulesVersion", "Rebuild")]
    [Arguments("futureSchema", "Rebuild")]
    [Arguments("runId", "does not match")]
    [Arguments("releaseIdentity", "release identity")]
    [Arguments("pgnName", "PGN name")]
    [Arguments("missingBinary", "is missing")]
    [Arguments("unmapped", "Invalid remote job")]
    [Arguments("duplicate", "Invalid remote job")]
    [Arguments("integerEnum", "Invalid remote job")]
    [Arguments("missingRoundCount", "Invalid remote job")]
    [Arguments("missingHash", "Invalid remote job")]
    [Arguments("nullSchedule", "Invalid remote job")]
    [Arguments("bookTraversal", "Invalid remote job")]
    [Arguments("epdBookWithPlies", "Invalid remote job")]
    [Arguments("ponderingGauntlet", "exactly one matching")]
    public async Task RejectsInvalidWireJobBeforeStartingChildren(string mutation, string diagnostic)
    {
        using var sandbox = new RunnerFixture();
        var gauntlet = mutation is "releaseIdentity" or "pgnName" or "missingBinary" or "ponderingGauntlet";
        var (job, work, image) = await PrepareAsync(sandbox, gauntlet);
        var files = await StageAsync(job, work);
        if (mutation == "duplicate")
        {
            var path = Path.Combine(files.Root, "job.json");
            var original = await File.ReadAllTextAsync(path);
            await File.WriteAllTextAsync(path, "{\"protocolVersion\":2," + original[1..]);
        }
        else if (mutation == "missingBinary")
        {
            File.Delete(Path.Combine(image, "engines", "second", "second"));
        }
        else
        {
            await EditAsync(files, node =>
            {
                switch (mutation)
                {
                    case "releaseIdentity" or "pgnName": node["gauntlet"]!["opponents"]![1]![mutation] = "different"; break;
                    case "runId": node[mutation] = "20261204-143022-00000000"; break;
                    case "integerEnum": node["sprt"]!["mode"] = 0; break;
                    case "missingRoundCount": node["schedule"]!.AsObject().Remove("rounds"); break;
                    case "missingHash": node["schedule"]!.AsObject().Remove("hashMegabytes"); break;
                    case "nullSchedule": node["schedule"] = null; break;
                    case "futureSchema": node["protocolVersion"] = 4; node["newJobSchema"] = true; break;
                    case "bookTraversal": node["book"] = "../8moves_v3.pgn:16:" + job.Match.Book.Sha256; break;
                    case "epdBookWithPlies": node["book"] = "8moves_v3.epd:16:" + job.Match.Book.Sha256; break;
                    case "ponderingGauntlet": node["ponder"] = true; break;
                    default: node[mutation] = 999; break;
                }
            });
        }

        var protocol = new RemoteJobProtocol(new TournamentWorker(new FakeProcesses()), work, image);
        await Assert.That(async () => await protocol.ExecuteAsync(job.Id, _ => { }, default)).Throws<RunnerException>().WithMessageContaining(diagnostic);
        await Assert.That(File.Exists(files.Status)).IsFalse();
    }

    private static async Task<(PreparedJob Job, string Work, string Image)> PrepareAsync(RunnerFixture fixture, bool gauntlet)
    {
        var image = Path.Combine(fixture.Root, "image");
        var book = RunnerFixture.Write(image, "books/8moves_v3.pgn", "book");
        RunnerFixture.Write(image, "engines.json", RunnerFixture.RosterJson);
        RunnerFixture.Write(image, "engines/first/first", "opponent");
        RunnerFixture.Write(image, "engines/second/second", "opponent");
        var engines = Path.Combine(fixture.Root, "local published engines");
        RunnerFixture.Write(engines, "candidate/Veloce.Uci", "candidate");
        RunnerFixture.Write(engines, "baseline/Veloce.Uci", "baseline");
        var hash = await EngineSources.Sha256Async(book, default);
        MatchPlan plan = gauntlet ? RunnerFixture.Gauntlet(RunnerFixture.Book(hash))
            : new MatchPlan.HeadToHead(RunnerFixture.Schedule(), RunnerFixture.Book(hash), SprtBounds.Create(SprtMode.Nonreg));
        return (new PreparedJob(RunId.New(), plan, engines), Path.Combine(fixture.Root, "work"), image);
    }

    private static async Task<EvidenceFiles> StageAsync(PreparedJob job, string work)
    {
        using var bundle = await RemoteJobProtocol.PackAsync(job, default);
        var files = new EvidenceFiles(Directory.CreateDirectory(Path.Combine(work, job.Id.Value)).FullName);
        using var compressed = new GZipStream(File.OpenRead(bundle.Path), CompressionMode.Decompress);
        await TarFile.ExtractToDirectoryAsync(compressed, files.Root, overwriteFiles: false);
        return files;
    }

    private static async Task EditAsync(EvidenceFiles files, Action<JsonNode> edit)
    {
        var path = Path.Combine(files.Root, "job.json");
        var json = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        edit(json);
        await File.WriteAllTextAsync(path, json.ToJsonString());
    }
}
