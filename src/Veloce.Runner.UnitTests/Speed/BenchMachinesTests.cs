using System.Formats.Tar;
using System.IO.Compression;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Speed;

namespace Veloce.Runner.UnitTests.Speed;

public class BenchMachinesTests
{
    private static readonly RunId Id = RunId.Parse("20261215-101500-abcdef01");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 15, 0, TimeSpan.Zero);

    [Test]
    [Arguments(0)]
    [Arguments(5)]
    public async Task RunAsyncUploadsExtractsStopsWatchdogThenRunsBody(int watchdogExit)
    {
        using var sandbox = new RunnerFixture();
        var (engines, scratch) = PrepareEngines(sandbox, withBaseline: true);
        var events = new List<string>();
        var uploadedEntries = new List<string>();
        var processes = new FakeProcesses
        {
            Capture = (start, _, _) =>
            {
                if (start.FileName == "scp")
                {
                    events.Add($"upload:{start.ArgumentList[^1]}");
                    var localArchive = start.ArgumentList[^2];
                    using var zip = new GZipStream(File.OpenRead(localArchive), CompressionMode.Decompress);
                    using var tar = new TarReader(zip);
                    while (tar.GetNextEntry() is { } entry)
                        uploadedEntries.Add(entry.Name);
                    return Task.FromResult(Output(0));
                }

                var remoteCommand = start.ArgumentList[^1];
                events.Add($"ssh:{remoteCommand}");
                return Task.FromResult(Output(remoteCommand == RemoteLayout.StopStageWatchdog ? watchdogExit : 0));
            }
        };

        var result = await SshBenchMachine.RunAsync(processes, new FixedClock(Now), Machine(sandbox, Now.AddMinutes(10)), Id, engines,
            withBaseline: true, scratch, (machine, _) =>
            {
                events.Add($"body:{machine.Name}:{machine.Label}:{machine.WorkPath("profile.nettrace")}");
                return Task.FromResult("measured");
            }, default);

        await Assert.That(result).IsEqualTo("measured");
        await Assert.That(events.SequenceEqual([
            $"upload:ubuntu@198.51.100.20:/work/{Id}.engines.tar.gz",
            $"ssh:mkdir -p /work/{Id} && tar -xzf /work/{Id}.engines.tar.gz -C /work/{Id} && rm -f /work/{Id}.engines.tar.gz",
            $"ssh:{RemoteLayout.StopStageWatchdog}",
            $"body:c7a.16xlarge i-0123456789abcdef0 (us-east-2a):c7a.16xlarge:/work/{Id}/profile.nettrace"
        ])).IsTrue();
        await Assert.That(uploadedEntries).Contains("candidate/Veloce.Uci");
        await Assert.That(uploadedEntries).Contains("baseline/Veloce.Uci");
        await Assert.That(uploadedEntries).DoesNotContain("job.json");
        await Assert.That(File.Exists(Path.Combine(scratch, $"{Id}.engines.tar.gz"))).IsFalse();
    }

    [Test]
    [Arguments(1)]
    [Arguments(126)]
    public async Task RunAsyncRefusesToMeasureWhenStageWatchdogStopFails(int exitCode)
    {
        using var sandbox = new RunnerFixture();
        var (engines, scratch) = PrepareEngines(sandbox, withBaseline: false);
        var bodyRan = false;
        var processes = new FakeProcesses
        {
            Capture = (start, _, _) =>
            {
                if (start.FileName == "ssh" && start.ArgumentList[^1] == RemoteLayout.StopStageWatchdog)
                    return Task.FromResult(Output(exitCode, error: "sudo: permission denied"));
                return Task.FromResult(Output(0));
            }
        };

        await Assert.That(async () => await SshBenchMachine.RunAsync(processes, new FixedClock(Now), Machine(sandbox, Now.AddMinutes(10)),
            Id, engines, withBaseline: false, scratch, (_, _) =>
            {
                bodyRan = true;
                return Task.FromResult(0);
            }, default))
            .Throws<RunnerException>()
            .WithMessageContaining("stage watchdog")
            .And.WithMessageContaining("sudo: permission denied");
        await Assert.That(bodyRan).IsFalse();
    }

    [Test]
    public async Task RunAsyncRejectsSymbolicLinksBeforeUploading()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var sandbox = new RunnerFixture();
        var (engines, scratch) = PrepareEngines(sandbox, withBaseline: false);
        File.CreateSymbolicLink(Path.Combine(engines, "candidate", "link"), "/outside");
        var calls = 0;
        var processes = new FakeProcesses
        {
            Capture = (_, _, _) =>
            {
                calls++;
                return Task.FromResult(Output(0));
            }
        };

        await Assert.That(async () => await SshBenchMachine.RunAsync(processes, new FixedClock(Now),
            Machine(sandbox, Now.AddMinutes(10)), Id, engines, withBaseline: false, scratch,
            (_, _) => Task.FromResult(0), default))
            .Throws<RunnerException>();
        await Assert.That(calls).IsEqualTo(0);
    }

    [Test]
    [Arguments(0)]
    [Arguments(-5)]
    public async Task RunAsyncFailsImmediatelyWhenAttachDeadlineHasElapsed(int offsetSeconds)
    {
        using var sandbox = new RunnerFixture();
        var (engines, scratch) = PrepareEngines(sandbox, withBaseline: false);
        var calls = 0;
        var processes = new FakeProcesses
        {
            Capture = (_, _, _) =>
            {
                calls++;
                return Task.FromResult(Output(0));
            }
        };

        await Assert.That(async () => await SshBenchMachine.RunAsync(processes, new FixedClock(Now),
            Machine(sandbox, Now.AddSeconds(offsetSeconds)), Id, engines, withBaseline: false, scratch,
            (_, _) => Task.FromResult(0), default))
            .Throws<RunnerException>()
            .WithMessageContaining("--max-seconds");
        await Assert.That(calls).IsEqualTo(0);
    }

    [Test]
    public async Task RunAsyncConvertsMidBodyAttachDeadlineExpiryIntoRunnerException()
    {
        using var sandbox = new RunnerFixture();
        var (engines, scratch) = PrepareEngines(sandbox, withBaseline: false);
        var clock = new ManualClock(Now);
        var processes = new FakeProcesses { Capture = (_, _, _) => Task.FromResult(Output(0)) };

        await Assert.That(async () => await SshBenchMachine.RunAsync(processes, clock,
            Machine(sandbox, Now.AddSeconds(30)), Id, engines, withBaseline: false, scratch,
            async (_, runCt) =>
            {
                clock.Advance(TimeSpan.FromSeconds(31));
                await Task.Delay(Timeout.Infinite, runCt);
                return 0;
            }, default))
            .Throws<RunnerException>()
            .WithMessageContaining("--max-seconds");
    }

    [Test]
    public async Task RunAsyncPropagatesCallerCancellationInsteadOfDeadlineError()
    {
        using var sandbox = new RunnerFixture();
        var (engines, scratch) = PrepareEngines(sandbox, withBaseline: false);
        using var caller = new CancellationTokenSource();
        var processes = new FakeProcesses { Capture = (_, _, _) => Task.FromResult(Output(0)) };

        await Assert.That(async () => await SshBenchMachine.RunAsync(processes, new FixedClock(Now),
            Machine(sandbox, Now.AddMinutes(10)), Id, engines, withBaseline: false, scratch,
            async (_, runCt) =>
            {
                caller.Cancel();
                await Task.Delay(Timeout.Infinite, runCt);
                return 0;
            }, caller.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task StartQuotesExecutableArgumentsAndEnvironmentWithExec()
    {
        using var sandbox = new RunnerFixture();
        var (engines, scratch) = PrepareEngines(sandbox, withBaseline: true);
        var started = new List<string>();
        var processes = new FakeProcesses
        {
            Capture = (_, _, _) => Task.FromResult(Output(0)),
            Conversation = start =>
            {
                started.Add(start.ArgumentList[^1]);
                return new FakeEngine();
            }
        };

        await SshBenchMachine.RunAsync(processes, new FixedClock(Now), Machine(sandbox, Now.AddMinutes(10)), Id, engines,
            withBaseline: true, scratch, (machine, _) =>
            {
                machine.Start(EngineSide.Candidate, ["bench", "12"], new Dictionary<string, string>
                {
                    ["DOTNET_EnableEventPipe"] = "1",
                    ["NOTE"] = "it's $HOME; rm -rf /"
                });
                machine.Start(EngineSide.Baseline, ["arg with space", "o'clock"]);
                return Task.FromResult(0);
            }, default);

        await Assert.That(started[0]).IsEqualTo(
            $"exec env 'DOTNET_EnableEventPipe=1' 'NOTE=it'\\''s $HOME; rm -rf /' '/work/{Id}/candidate/Veloce.Uci' 'bench' '12'");
        await Assert.That(started[1]).IsEqualTo(
            $"exec '/work/{Id}/baseline/Veloce.Uci' 'arg with space' 'o'\\''clock'");
    }

    [Test]
    public async Task ReadLoadParsesProcLoadavgAndNproc()
    {
        using var sandbox = new RunnerFixture();
        var (engines, scratch) = PrepareEngines(sandbox, withBaseline: false);
        var response = "0.42 0.30 0.20 1/200 1234\n64\n";
        var exitCode = 0;
        var processes = new FakeProcesses
        {
            Capture = (start, _, _) => Task.FromResult(start.FileName == "ssh" && start.ArgumentList[^1] == "cat /proc/loadavg && nproc"
                ? Output(exitCode, stdout: response)
                : Output(0))
        };

        await SshBenchMachine.RunAsync(processes, new FixedClock(Now), Machine(sandbox, Now.AddMinutes(10)), Id, engines,
            withBaseline: false, scratch, async (machine, ct) =>
            {
                await Assert.That(await machine.ReadLoadAsync(ct)).IsEqualTo(new MachineLoad(0.42, 64));
                response = "malformed\n";
                await Assert.That(await machine.ReadLoadAsync(ct)).IsNull();
                response = "0.42 0.30\n64\n";
                exitCode = 255;
                await Assert.That(await machine.ReadLoadAsync(ct)).IsNull();
                return 0;
            }, default);
    }

    [Test]
    public async Task FetchDownloadsToPartialThenMovesAtomicallyAndRejectsEmptyOrFailedDownloads()
    {
        using var sandbox = new RunnerFixture();
        var (engines, scratch) = PrepareEngines(sandbox, withBaseline: false);
        string? downloadMode = "ok";
        var observedPartialDuringDownload = false;
        var processes = new FakeProcesses
        {
            Capture = (start, _, _) =>
            {
                if (start.FileName == "scp" && start.ArgumentList[^2].StartsWith("ubuntu@", StringComparison.Ordinal))
                {
                    var target = start.ArgumentList[^1];
                    observedPartialDuringDownload = target.EndsWith(".partial", StringComparison.Ordinal);
                    if (downloadMode == "ok")
                        File.WriteAllText(target, "trace-data");
                    else if (downloadMode == "empty")
                        File.WriteAllText(target, "");
                    return Task.FromResult(Output(downloadMode == "fail" ? 1 : 0, error: downloadMode == "fail" ? "scp failed" : ""));
                }

                return Task.FromResult(Output(0));
            }
        };

        await SshBenchMachine.RunAsync(processes, new FixedClock(Now), Machine(sandbox, Now.AddMinutes(10)), Id, engines,
            withBaseline: false, scratch, async (machine, ct) =>
            {
                var okDest = Path.Combine(sandbox.Root, "ok.nettrace");
                await machine.FetchAsync(machine.WorkPath("profile.nettrace"), okDest, ct);
                await Assert.That(observedPartialDuringDownload).IsTrue();
                await Assert.That(File.Exists(okDest)).IsTrue();
                await Assert.That(File.Exists(okDest + ".partial")).IsFalse();
                await Assert.That(await File.ReadAllTextAsync(okDest, ct)).IsEqualTo("trace-data");

                downloadMode = "empty";
                var emptyDest = Path.Combine(sandbox.Root, "empty.nettrace");
                await Assert.That(async () => await machine.FetchAsync(machine.WorkPath("profile.nettrace"), emptyDest, ct))
                    .Throws<RunnerException>();
                await Assert.That(File.Exists(emptyDest)).IsFalse();
                await Assert.That(File.Exists(emptyDest + ".partial")).IsFalse();

                downloadMode = "fail";
                var failDest = Path.Combine(sandbox.Root, "fail.nettrace");
                await Assert.That(async () => await machine.FetchAsync(machine.WorkPath("profile.nettrace"), failDest, ct))
                    .Throws<RunnerException>().WithMessageContaining("scp failed");
                await Assert.That(File.Exists(failDest)).IsFalse();
                await Assert.That(File.Exists(failDest + ".partial")).IsFalse();
                return 0;
            }, default);
    }

    private static (string Engines, string Scratch) PrepareEngines(RunnerFixture sandbox, bool withBaseline)
    {
        var engines = Path.Combine(sandbox.Root, "engines");
        var scratch = Directory.CreateDirectory(Path.Combine(sandbox.Root, "scratch")).FullName;
        RunnerFixture.Write(engines, "candidate/Veloce.Uci", "candidate-binary");
        if (withBaseline)
            RunnerFixture.Write(engines, "baseline/Veloce.Uci", "baseline-binary");
        return (engines, scratch);
    }

    private static RemoteMachine Machine(RunnerFixture sandbox, DateTimeOffset attachDeadline) => new(
        new SshEndpoint("198.51.100.20", Path.Combine(sandbox.Root, "client"), Path.Combine(sandbox.Root, "known_hosts")),
        attachDeadline, "c7a.16xlarge", "i-0123456789abcdef0 (us-east-2a)");

    private static CapturedChild Output(int code, string stdout = "", string error = "") =>
        new(new ChildExit(code, null, false), stdout, error);

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private readonly List<(DateTimeOffset Due, TimerCallback Callback, object? State)> timers = [];
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan delta)
        {
            now += delta;
            for (var i = timers.Count - 1; i >= 0; i--)
            {
                if (timers[i].Due <= now)
                {
                    var (_, callback, state) = timers[i];
                    timers.RemoveAt(i);
                    callback(state);
                }
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var entry = (now + dueTime, callback, state);
            if (dueTime != Timeout.InfiniteTimeSpan)
                timers.Add(entry);
            return new Handle(timers, entry);
        }

        private sealed class Handle(List<(DateTimeOffset Due, TimerCallback Callback, object? State)> timers,
            (DateTimeOffset Due, TimerCallback Callback, object? State) entry) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() => timers.Remove(entry);
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
