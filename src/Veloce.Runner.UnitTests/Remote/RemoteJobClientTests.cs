using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;

namespace Veloce.Runner.UnitTests.Remote;

public class RemoteJobClientTests
{
    private static readonly RunId Id = RunId.Parse("20261206-111530-abcdef01");

    [Test]
    [Arguments("upload")]
    [Arguments("stage")]
    public async Task StagingRetriesWithFreshPathsButAttachRunsOnce(string failed)
    {
        using var fixture = new JobTransport();
        await fixture.WriteReceiptAsync();
        fixture.FailFirst = failed;
        fixture.AttachExit = new ChildExit(255, null, false);

        var evidence = await fixture.RunAsync();

        await Assert.That(fixture.Uploads.SequenceEqual([
            $"ubuntu@198.51.100.20:/work/{Id}.1.tar.gz.partial", $"ubuntu@198.51.100.20:/work/{Id}.2.tar.gz.partial"
        ])).IsTrue();
        await Assert.That(fixture.Stages.SequenceEqual(failed == "stage" ? ["1", "2"] : ["2"])).IsTrue();
        await Assert.That(fixture.Attaches).IsEqualTo(1);
        await Assert.That(fixture.Downloads[0]).IsEqualTo("status.json");
        await Assert.That(evidence.Receipt.Stop).IsEqualTo(WorkerStop.Finished);
        await Assert.That(await MatchValidation.RequireFinishedAsync(Id, fixture.Plan, evidence, default)).IsEqualTo(FinishReason.SprtH1);
        await Assert.That(File.Exists(fixture.Local.Status)).IsTrue();
    }

    [Test]
    public async Task InvalidArtifactNeverPublishesACompletedReceipt()
    {
        using var fixture = new JobTransport();
        await fixture.WriteReceiptAsync();
        await File.WriteAllTextAsync(fixture.Remote.Pgn, "unverified game");

        await Assert.That(async () => await fixture.RunAsync()).Throws<RunnerException>().WithMessageContaining("does not match its receipt");
        await Assert.That(File.Exists(fixture.Local.Pgn)).IsFalse();
        await Assert.That(File.Exists(fixture.Local.Status)).IsFalse();
    }

    [Test]
    public async Task MissingReceiptSalvagesDiagnosticsWithoutPublishingEvidence()
    {
        using var fixture = new JobTransport { AttachExit = new ChildExit(255, null, false) };
        await fixture.WriteReceiptAsync();
        File.Delete(fixture.Remote.Status);

        await Assert.That(async () => await fixture.RunAsync()).Throws<RunnerException>().WithMessageContaining("Salvaged unverified diagnostics");
        await Assert.That(fixture.Downloads.SequenceEqual(["status.json", "status.json", "fastchess.log", "games.pgn"])).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(fixture.Local.Root, "games.salvaged.pgn")))
            .IsEqualTo(await File.ReadAllTextAsync(fixture.Remote.Pgn));
        await Assert.That(File.Exists(fixture.Local.Status)).IsFalse();
        await Assert.That(File.Exists(fixture.Local.Pgn)).IsFalse();
    }

    [Test]
    public async Task CallerCancellationRecoversOnAFreshTokenButDoesNotReturnSuccess()
    {
        using var caller = new CancellationTokenSource();
        using var fixture = new JobTransport { AtAttach = caller.Cancel };
        await fixture.WriteReceiptAsync();

        await Assert.That(async () => await fixture.RunAsync(caller.Token)).Throws<OperationCanceledException>();
        await Assert.That(fixture.DownloadedWithCancellation).IsFalse();
        await Assert.That(File.Exists(fixture.Local.Status)).IsTrue();
        await Assert.That(fixture.Attaches).IsEqualTo(1);
    }

    [Test]
    public async Task ElapsedAttachDeadlineDoesNotStageOrStartTheWorker()
    {
        using var fixture = new JobTransport();
        await Assert.That(async () => await fixture.RunAsync(deadline: DateTimeOffset.UtcNow.AddSeconds(-1))).Throws<RunnerException>()
            .WithMessageContaining("attach deadline elapsed");
        await Assert.That(fixture.Uploads.Count).IsEqualTo(0);
        await Assert.That(fixture.Attaches).IsEqualTo(0);
        await Assert.That(File.Exists(fixture.Local.Status)).IsFalse();
    }

    private sealed class JobTransport : IDisposable
    {
        private readonly RunnerFixture fixture = new();
        private readonly FakeProcesses processes;
        private readonly SshEndpoint ssh;

        public JobTransport()
        {
            Local = new EvidenceFiles(Directory.CreateDirectory(Path.Combine(fixture.Root, "local results")).FullName);
            Remote = new EvidenceFiles(Directory.CreateDirectory(Path.Combine(fixture.Root, "remote results")).FullName);
            ssh = new SshEndpoint("198.51.100.20", Path.Combine(fixture.Root, "private key"), Path.Combine(fixture.Root, "known hosts"));
            processes = new FakeProcesses
            {
                Capture = (start, ct, _) =>
                {
                    RequirePinning(start.ArgumentList);
                    var source = start.ArgumentList[^2];
                    var destination = start.ArgumentList[^1];
                    if (start.FileName == "ssh")
                    {
                        Stages.Add(destination.Split(' ')[^1]);
                        return Task.FromResult(Output(FailFirst == "stage" && Stages.Count == 1 ? 1 : 0));
                    }
                    if (start.FileName != "scp")
                        throw new InvalidOperationException("Only SSH and SCP are expected for a remote job.");
                    if (destination.StartsWith("ubuntu@", StringComparison.Ordinal))
                    {
                        if (!File.Exists(source))
                            throw new InvalidOperationException("SCP upload has no staged local bundle.");
                        Uploads.Add(destination);
                        return Task.FromResult(Output(FailFirst == "upload" && Uploads.Count == 1 ? 1 : 0));
                    }

                    DownloadedWithCancellation |= ct.IsCancellationRequested;
                    var name = source.Split('/')[^1];
                    Downloads.Add(name);
                    var path = Path.Combine(Remote.Root, name);
                    if (!File.Exists(path))
                        return Task.FromResult(Output(1));
                    if (name != "status.json" && File.Exists(Local.Status))
                        throw new InvalidOperationException("Receipt published before artifacts were recovered.");
                    File.Copy(path, destination);
                    return Task.FromResult(Output(0));
                },
                Stream = (start, _, _) =>
                {
                    RequirePinning(start.ArgumentList);
                    if (start.FileName != "ssh" || start.ArgumentList[^1] != $"/opt/veloce/remote-job.sh run {Id}")
                        throw new InvalidOperationException("Expected the worker attach command.");
                    Attaches++;
                    AtAttach?.Invoke();
                    return Task.FromResult(AttachExit);
                }
            };
        }

        public EvidenceFiles Local { get; }
        public EvidenceFiles Remote { get; }
        public MatchPlan.HeadToHead Plan { get; } = new(RunnerFixture.Schedule(), RunnerFixture.Book(), SprtBounds.Create(SprtMode.Gain));
        public string? FailFirst { get; set; }
        public int Attaches { get; private set; }
        public bool DownloadedWithCancellation { get; private set; }
        public List<string> Uploads { get; } = [];
        public List<string> Stages { get; } = [];
        public List<string> Downloads { get; } = [];
        public ChildExit AttachExit { get; set; } = RunnerFixture.Success;
        public Action? AtAttach { get; set; }

        public async Task<ExecutionEvidence> RunAsync(CancellationToken ct = default, DateTimeOffset? deadline = null)
        {
            var engines = Path.Combine(fixture.Root, "engines");
            RunnerFixture.Write(engines, "candidate/Veloce.Uci", "candidate");
            RunnerFixture.Write(engines, "baseline/Veloce.Uci", "baseline");
            using var bundle = await RemoteJobProtocol.PackAsync(new PreparedJob(Id, Plan, engines), ct);
            return await new RemoteJobClient(processes, TimeProvider.System).RunAsync(ssh, bundle, Local,
                deadline ?? DateTimeOffset.UtcNow.AddMinutes(1), _ => { }, ct);
        }

        public async Task WriteReceiptAsync()
        {
            RunnerFixture.WriteMatch(Remote, "sprt_h1");
            await File.WriteAllTextAsync(Remote.FastchessLog, "Games: 20\n");
            var exit = RunnerFixture.Success;
            var receipt = new WorkerReceipt(1, Id.Value, WorkerStop.Finished,
                [new(WorkerStage.Compliance, "candidate", exit), new(WorkerStage.Compliance, "baseline", exit), new(WorkerStage.Fastchess, null, exit)],
                await ReceiptFile.HashArtifactsAsync(Remote, default), null);
            await ReceiptFile.WriteAsync(Remote, receipt, default);
        }

        public void Dispose() => fixture.Dispose();

        private static CapturedChild Output(int code) => new(new ChildExit(code, null, false), "", "");

        private static void RequirePinning(IList<string> args)
        {
            if (!args.Contains("StrictHostKeyChecking=yes") || !args.Contains("HostKeyAlias=veloce-runner-host")
                || !args.Any(arg => arg.StartsWith("UserKnownHostsFile=", StringComparison.Ordinal)))
                throw new InvalidOperationException("Every transport command must use the pre-pinned host key.");
        }
    }
}
