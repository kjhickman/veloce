using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Fly;
using Veloce.Runner.Processes;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Fly;

public class FlyHostTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunsFlyLifecycleAndRecoversVerifiedEvidence(bool gauntlet)
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, gauntlet);

        var evidence = await run.ExecuteAsync();

        var expected = new List<string> { "apps list", "machine run", "machine list", "machine wait", "probe", "put", "stage", "attach",
            "get status.json", "get games.pgn", "get events.ndjson", "get fastchess.log" };
        if (gauntlet)
            expected.AddRange(["get anchors.csv", "get ratings.csv", "get ratings.txt"]);
        expected.Add("machine destroy");
        await Assert.That(run.Calls.SequenceEqual(expected)).IsTrue();
        await Assert.That(run.Name).IsEqualTo(FlyTest.Name);
        await Assert.That(run.Output.Single().Text).IsEqualTo("remote match output");
        await Assert.That(evidence.Receipt.Stop).IsEqualTo(WorkerStop.Finished);
        await Assert.That(evidence.Receipt.Stages.Last().Stage).IsEqualTo(gauntlet ? WorkerStage.Ordo : WorkerStage.Fastchess);
        await Assert.That(File.Exists(evidence.Files.Status)).IsTrue();
        await Assert.That(Directory.EnumerateFiles(evidence.Files.Root, "*.partial.*").Any()).IsFalse();
        await Assert.That(File.Exists(run.LocalBundle)).IsFalse();
        await ReceiptFile.VerifyArtifactsAsync(evidence, default);
        run.AssertDestroyed();
    }

    [Test]
    [Arguments(nameof(Fault.Compliance), 29)]
    [Arguments(nameof(Fault.Fastchess), 31)]
    public async Task WrapperExitOneDoesNotHideExactWorkerStageExit(string stage, int code)
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, false, Enum.Parse<Fault>(stage));

        var evidence = await run.ExecuteAsync();

        await Assert.That(run.WrapperExit).IsEqualTo(1);
        await Assert.That(evidence.Receipt.Stop).IsEqualTo(WorkerStop.Failed);
        await Assert.That(evidence.Receipt.Stages.Last().Stage.ToString()).IsEqualTo(stage);
        await Assert.That(evidence.Receipt.Stages.Last().Exit.Code).IsEqualTo(code);
        await Assert.That(run.Calls.Count(call => call == "attach")).IsEqualTo(1);
        run.AssertDestroyed();
    }

    [Test]
    [Arguments(nameof(Fault.FirstUploadFails))]
    [Arguments(nameof(Fault.FirstStageFails))]
    public async Task StagingRetryUsesFreshRemotePathsAndAttachesOnce(string fault)
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, false, Enum.Parse<Fault>(fault));

        var evidence = await run.ExecuteAsync();

        await Assert.That(run.Uploads.SequenceEqual([$"/work/{run.Id}.1.tar.gz.partial", $"/work/{run.Id}.2.tar.gz.partial"])).IsTrue();
        await Assert.That(run.Calls.Count(call => call == "stage")).IsEqualTo(fault == nameof(Fault.FirstStageFails) ? 2 : 1);
        await Assert.That(run.Calls.Count(call => call == "attach")).IsEqualTo(1);
        await Assert.That(evidence.Receipt.Stop).IsEqualTo(WorkerStop.Finished);
        run.AssertDestroyed();
    }

    [Test]
    public async Task RetrievalRetryDoesNotOverwritePriorPartialFile()
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, false, Fault.FirstDownloadFails);

        var evidence = await run.ExecuteAsync();

        var attempts = run.Downloads.Where(path => path.StartsWith(evidence.Files.Status + ".partial.", StringComparison.Ordinal)).ToArray();
        await Assert.That(attempts.Length).IsEqualTo(2);
        await Assert.That(attempts[0] == attempts[1]).IsFalse();
        await Assert.That(File.Exists(evidence.Files.Status)).IsTrue();
        await ReceiptFile.VerifyArtifactsAsync(evidence, default);
        run.AssertDestroyed();
    }

    [Test]
    public async Task ModifiedArtifactCannotBePublishedAndStillDestroysMachine()
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, false, Fault.CorruptedPgn);

        await Assert.That(async () => await run.ExecuteAsync()).Throws<RunnerException>().WithMessageContaining("'games.pgn' does not match");

        await Assert.That(File.Exists(run.LocalFiles.Pgn)).IsFalse();
        await Assert.That(File.Exists(run.LocalFiles.Status)).IsFalse();
        run.AssertDestroyed();
    }

    [Test]
    public async Task LostAttachSalvagesDiagnosticsWithoutClaimingResultOrAttachingAgain()
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, false, Fault.LostAttach);

        await Assert.That(async () => await run.ExecuteAsync()).Throws<RunnerException>()
            .WithMessageContaining("Cannot recover 'status.json'")
            .And.WithMessageContaining("fastchess.salvaged.log")
            .And.WithMessageContaining("games.salvaged.pgn");

        await Assert.That(run.Calls.Count(call => call == "attach")).IsEqualTo(1);
        await Assert.That(File.Exists(run.LocalFiles.Pgn)).IsFalse();
        await Assert.That(File.Exists(run.LocalFiles.FastchessLog)).IsFalse();
        await Assert.That(File.Exists(Path.Combine(run.LocalFiles.Root, "games.salvaged.pgn"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(run.LocalFiles.Root, "fastchess.salvaged.log"))).IsTrue();
        await Assert.That(Directory.EnumerateFiles(run.LocalFiles.Root, "*.partial.*").Any()).IsFalse();
        run.AssertDestroyed();
    }

    [Test]
    [Arguments(nameof(Fault.CancelLaunch))]
    [Arguments(nameof(Fault.CancelAttach))]
    [Arguments(nameof(Fault.CancelRecovery))]
    public async Task CallerCancellationStillDestroysWithFreshToken(string phase)
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, false, Enum.Parse<Fault>(phase));

        await Assert.That(async () => await run.ExecuteAsync()).Throws<OperationCanceledException>();

        var recoveredReceipt = phase != nameof(Fault.CancelLaunch);
        await Assert.That(File.Exists(run.LocalFiles.Status)).IsEqualTo(recoveredReceipt);
        if (recoveredReceipt)
        {
            var receipt = await ReceiptFile.ReadAsync(run.LocalFiles, run.Id, default);
            await Assert.That(receipt.Stop).IsEqualTo(WorkerStop.Finished);
        }
        else
        {
            await Assert.That(run.Calls.TakeLast(2).SequenceEqual(["machine list", "machine destroy"])).IsTrue();
            await Assert.That(run.Calls.Contains("attach")).IsFalse();
        }

        run.AssertDestroyed();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RecoveryExceptionStillDestroysMachine(bool unexpected)
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, false, unexpected ? Fault.UnexpectedRecoveryException : Fault.RecoveryException);

        if (unexpected)
            await Assert.That(async () => await run.ExecuteAsync()).Throws<InvalidOperationException>().WithMessageContaining("unexpected recovery failure");
        else
            await Assert.That(async () => await run.ExecuteAsync()).Throws<RunnerException>().WithMessageContaining("recovery read failed");

        run.AssertDestroyed();
    }

    [Test]
    public async Task UnconfirmedDestroyBlocksFinishedReceipt()
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, false, Fault.DestroyFails);

        await Assert.That(async () => await run.ExecuteAsync()).Throws<RunnerException>()
            .WithMessageContaining($"'{FlyTest.App.Name}' for Machine '{FlyTest.Name}' (ID 'my-machine')");

        await Assert.That(await File.ReadAllTextAsync(run.LocalFiles.Status)).Contains("\"stop\":\"finished\"");
        await Assert.That(run.Calls.TakeLast(2).SequenceEqual(["machine destroy", "machine list"])).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WatchdogDeadlineReturnsOnlyVerifiedFinishedReceipt(bool finished)
    {
        using var sandbox = new RunnerFixture();
        using var run = new Lifecycle(sandbox, false, finished ? Fault.WatchdogWithReceipt : Fault.WatchdogWithoutReceipt);

        if (finished)
        {
            var evidence = await run.ExecuteAsync();
            await Assert.That(evidence.Receipt.Stop).IsEqualTo(WorkerStop.Finished);
        }
        else
        {
            await Assert.That(async () => await run.ExecuteAsync()).Throws<RunnerException>().WithMessageContaining("watchdog attach deadline");
        }

        run.AssertDestroyed();
    }

    private enum Fault
    {
        None, Compliance, Fastchess, FirstUploadFails, FirstStageFails, FirstDownloadFails, CorruptedPgn, LostAttach,
        CancelLaunch, CancelAttach, CancelRecovery, RecoveryException, UnexpectedRecoveryException, DestroyFails, WatchdogWithReceipt, WatchdogWithoutReceipt
    }

    private sealed class Lifecycle : IDisposable
    {
        private readonly bool gauntlet;
        private readonly Fault fault;
        private readonly Repository repo;
        private readonly string image;
        private readonly string work;
        private readonly OpeningSnapshot book;
        private readonly PreparedJob job;
        private readonly EvidenceFiles remoteFiles;
        private readonly CancellationTokenSource caller = new();
        private readonly FlyTest.Clock clock = new();
        private readonly FlyMachines fly;
        private CancellationToken destroyToken;
        private bool destroyed;

        public Lifecycle(RunnerFixture sandbox, bool gauntlet, Fault fault = Fault.None)
        {
            this.gauntlet = gauntlet;
            this.fault = fault;
            repo = new Repository(sandbox.Root);
            image = Path.Combine(sandbox.Root, "image");
            work = Path.Combine(sandbox.Root, "work");
            var bookPath = RunnerFixture.Write(image, "8moves_v3.pgn", "book");
            book = new OpeningSnapshot(bookPath, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("book"u8)));
            RunnerFixture.Write(image, "engines.json", RunnerFixture.RosterJson);
            RunnerFixture.Write(image, "engines/first/first", "first");
            RunnerFixture.Write(image, "engines/second/second", "second");
            var engines = Path.Combine(sandbox.Root, "engines");
            RunnerFixture.Write(engines, "candidate/Veloce.Uci", "candidate");
            RunnerFixture.Write(engines, "baseline/Veloce.Uci", "baseline");
            MatchPlan match = gauntlet ? RunnerFixture.Gauntlet(book.Sha256)
                : new MatchPlan.Sprt(RunnerFixture.Schedule(), book.Sha256, SprtBounds.Create(SprtMode.Gain));
            job = new PreparedJob(Id, match, engines);
            remoteFiles = new EvidenceFiles(Path.Combine(work, Id.Value));
            LocalFiles = new EvidenceFiles(Directory.CreateDirectory(Path.Combine(sandbox.Root, "local result")).FullName);
            var processes = new FakeProcesses { Capture = CaptureAsync, Stream = AttachAsync };
            fly = new FlyMachines(processes, clock);
        }

        public RunId Id { get; } = RunId.Parse("20261204-143022-a1b2c3d4");
        public EvidenceFiles LocalFiles { get; }
        public List<string> Calls { get; } = [];
        public List<string> Uploads { get; } = [];
        public List<string> Downloads { get; } = [];
        public List<RunLine> Output { get; } = [];
        public string? Name { get; private set; }
        public string? LocalBundle { get; private set; }
        public int? WrapperExit { get; private set; }

        public async Task<ExecutionEvidence> ExecuteAsync()
        {
            var target = new Target.Fly(FlyTest.App, new FlyVm(), FlyTest.Image, maxSeconds: 300);
            var host = await fly.ResolveAsync(target, repo, null, book, caller.Token);
            return await host.ExecuteAsync(job, LocalFiles, Output.Add, caller.Token);
        }

        public void Dispose() => caller.Dispose();

        public void AssertDestroyed()
        {
            if (!destroyed || Calls.Last() != "machine destroy" || !destroyToken.CanBeCanceled || destroyToken.IsCancellationRequested || destroyToken == caller.Token)
                throw new InvalidOperationException("Expected exactly one successful Machine teardown with an independent, live token");
        }

        private async Task<CapturedChild> CaptureAsync(ProcessStartInfo start, CancellationToken ct, string? standardInput)
        {
            FlyTest.Checked(start, true);
            var args = start.ArgumentList;
            var command = $"{args[0]} {args[1]}";
            ct.ThrowIfCancellationRequested();
            switch (command)
            {
                case "apps list":
                    Calls.Add(command);
                    return FlyTest.Output(FlyTest.AppList);
                case "machine run":
                    Calls.Add(command);
                    Name = args[args.IndexOf("--name") + 1];
                    if (fault == Fault.CancelLaunch)
                    {
                        caller.Cancel();
                        ct.ThrowIfCancellationRequested();
                    }
                    return FlyTest.Output("Machine ID: my-machine\n");
                case "machine list":
                    Calls.Add(command);
                    return FlyTest.Output(Name is not null && !destroyed ? FlyTest.Machines(("my-machine", Name)) : FlyTest.Machines());
                case "machine wait":
                    Calls.Add(command);
                    if (args[2] != "my-machine")
                        throw new InvalidOperationException("Wait must address the launched Machine ID");
                    return FlyTest.Output();
                case "machine destroy":
                    Calls.Add(command);
                    if (args[2] != "my-machine" || Calls.Count(call => call == command) != 1)
                        throw new InvalidOperationException("Destroy must address the launched Machine ID once");
                    destroyToken = ct;
                    destroyed = fault != Fault.DestroyFails;
                    return FlyTest.Output(code: destroyed ? 0 : 1, error: destroyed ? "" : "API didn't destroy Machine");
                case "ssh console":
                    VerifySshMachine(start);
                    if (args[^1] == "/bin/true")
                    {
                        Calls.Add("probe");
                        return FlyTest.Output();
                    }
                    Calls.Add("stage");
                    var attempt = Uploads.Count;
                    if (args[^1] != $"/opt/veloce/remote-job.sh stage {Id} {attempt}" || Uploads[^1] != $"/work/{Id}.{attempt}.tar.gz.partial")
                        throw new InvalidOperationException("Stage must consume the uploaded attempt");
                    if (fault == Fault.FirstStageFails && attempt == 1)
                        return FlyTest.Output(code: 1);
                    Directory.CreateDirectory(remoteFiles.Root);
                    using (var zip = new GZipStream(File.OpenRead(LocalBundle!), CompressionMode.Decompress))
                        await TarFile.ExtractToDirectoryAsync(zip, remoteFiles.Root, overwriteFiles: false, ct);
                    return FlyTest.Output();
                case "ssh sftp" when args[2] == "put":
                    VerifySshMachine(start);
                    Calls.Add("put");
                    LocalBundle = args[3];
                    Uploads.Add(args[4]);
                    if (!File.Exists(LocalBundle))
                        throw new InvalidOperationException("Upload must read the packed local job");
                    return FlyTest.Output(code: fault == Fault.FirstUploadFails && Uploads.Count == 1 ? 1 : 0);
                case "ssh sftp" when args[2] == "get":
                    VerifySshMachine(start);
                    return await DownloadAsync(args[3], args[4], ct);
                default:
                    throw new InvalidOperationException($"Unexpected Fly command: {string.Join(' ', args)}");
            }
        }

        private async Task<CapturedChild> DownloadAsync(string remote, string partial, CancellationToken ct)
        {
            var name = Path.GetFileName(remote);
            Calls.Add($"get {name}");
            Downloads.Add(partial);
            if (remote != $"/work/{Id}/{name}" || !partial.StartsWith(Path.Combine(LocalFiles.Root, name) + ".partial.", StringComparison.Ordinal))
                throw new InvalidOperationException("SFTP must download from the current job to a partial path");
            if (name == "status.json")
            {
                if (fault == Fault.RecoveryException)
                    throw new IOException("recovery read failed");
                if (fault == Fault.UnexpectedRecoveryException)
                    throw new InvalidOperationException("unexpected recovery failure");
                if (fault == Fault.CancelRecovery)
                    caller.Cancel();
                if (!ct.CanBeCanceled || ct.IsCancellationRequested || ct == caller.Token)
                    throw new InvalidOperationException("Recovery must hold an independent, live token");
                if (fault == Fault.FirstDownloadFails && Downloads.Count == 1)
                {
                    await File.WriteAllTextAsync(partial, "incomplete", ct);
                    return FlyTest.Output(code: 1);
                }
            }

            var source = Path.Combine(remoteFiles.Root, name);
            if (!File.Exists(source))
                return FlyTest.Output(code: 1, error: "remote file not found");

            File.Copy(source, partial, overwrite: false);
            if (fault == Fault.CorruptedPgn && name == "games.pgn")
            {
                var bytes = await File.ReadAllBytesAsync(partial, ct);
                bytes[0] ^= 1;
                await File.WriteAllBytesAsync(partial, bytes, ct);
            }
            return FlyTest.Output();
        }

        private async Task<ChildExit> AttachAsync(ProcessStartInfo start, Action<RunLine> emit, CancellationToken ct)
        {
            VerifySshMachine(start);
            Calls.Add("attach");
            if (start.ArgumentList[^1] != $"/opt/veloce/remote-job.sh run {Id}" || !ct.CanBeCanceled || ct == caller.Token)
                throw new InvalidOperationException("Attach must run one fixed command and link the caller and watchdog tokens");

            if (fault == Fault.LostAttach)
            {
                RunnerFixture.WriteMatch(remoteFiles, "sprt_h0");
                File.WriteAllText(remoteFiles.FastchessLog, "match in progress");
                WrapperExit = 1;
                return new ChildExit(1, null, false);
            }

            if (fault == Fault.WatchdogWithoutReceipt)
            {
                clock.UtcNow = clock.UtcNow.AddSeconds(180);
                return new ChildExit(null, "SIGINT", true);
            }

            var protocol = new RemoteJobProtocol(new TournamentWorker(new FakeProcesses { Stream = RunWorkerAsync }), work, image);
            var exitCode = await protocol.ExecuteAsync(Id, emit, CancellationToken.None);
            if (fault == Fault.CancelAttach)
            {
                caller.Cancel();
                ct.ThrowIfCancellationRequested();
            }

            if (fault == Fault.WatchdogWithReceipt)
            {
                clock.UtcNow = clock.UtcNow.AddSeconds(180);
                return new ChildExit(null, "SIGINT", true);
            }

            WrapperExit = exitCode == 0 ? 0 : 1;
            return new ChildExit(WrapperExit, null, false);
        }

        private Task<ChildExit> RunWorkerAsync(ProcessStartInfo start, Action<RunLine> emit, CancellationToken ct)
        {
            if (start.ArgumentList[0] == "--compliance")
                return Task.FromResult(fault == Fault.Compliance ? new ChildExit(29, null, false) : RunnerFixture.Success);
            if (start.FileName == "/usr/local/bin/ordo")
            {
                RunnerFixture.WriteRatings(remoteFiles);
            }
            else
            {
                emit(new RunLine("remote match output", false));
                RunnerFixture.WriteMatch(remoteFiles, gauntlet ? "completed" : "sprt_h1");
                if (fault == Fault.Fastchess)
                    return Task.FromResult(new ChildExit(31, null, false));
            }

            return Task.FromResult(RunnerFixture.Success);
        }

        private static void VerifySshMachine(ProcessStartInfo start)
        {
            FlyTest.Checked(start, true);
            var args = start.ArgumentList;
            if (args[args.IndexOf("--app") + 1] != "veloce-runner" || args[args.IndexOf("--machine") + 1] != "my-machine")
                throw new InvalidOperationException("Every SSH or SFTP command must select exactly the launched Machine");
        }
    }
}
