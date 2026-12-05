using System.Diagnostics;
using System.Text.Json;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Fly;
using Veloce.Runner.Processes;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Fly;

public class FlyMachinesTests
{
    [Test]
    [Arguments("existing")]
    [Arguments("created")]
    [Arguments("reconciled")]
    [Arguments("wrong-org")]
    public async Task EnsureAppHonorsExactNameAndOrganization(string scenario)
    {
        var calls = new List<ProcessStartInfo>();
        var matches = FlyTest.AppList;
        const string wrongOrganization = """[{"Name":"veloce-runner","Organization":{"Slug":"other"}}]""";
        var fly = FlyTest.Service((start, _) =>
        {
            calls.Add(start);
            return start.ArgumentList[1] == "create"
                ? FlyTest.Output(code: scenario == "created" ? 0 : 1, error: "name already exists")
                : FlyTest.Output(scenario == "existing" || scenario == "reconciled" && calls.Count == 3 ? matches : wrongOrganization);
        });

        if (scenario == "wrong-org")
            await Assert.That(async () => await fly.EnsureAppAsync(FlyTest.App, default)).Throws<RunnerException>().WithMessageContaining("fly apps create");
        else
            await fly.EnsureAppAsync(FlyTest.App, default);

        await Assert.That(calls.Count).IsEqualTo(scenario switch { "existing" => 1, "created" => 2, _ => 3 });
        await Assert.That(calls[0].ArgumentList.SequenceEqual(["apps", "list", "--org", "personal", "--json"])).IsTrue();
        if (calls.Count > 1)
            await Assert.That(calls[1].ArgumentList.SequenceEqual(["apps", "create", "veloce-runner", "--org", "personal", "--yes", "--json"])).IsTrue();
        if (calls.Count > 2)
            await Assert.That(calls[2].ArgumentList.SequenceEqual(calls[0].ArgumentList)).IsTrue();
    }

    [Test]
    [Arguments("local")]
    [Arguments("remote")]
    [Arguments("remote-fallback")]
    public async Task BuildPinsImageAndPublishesFinalReceipt(string method)
    {
        using var sandbox = new RunnerFixture();
        var repo = new Repository(sandbox.Root);
        var calls = new List<ProcessStartInfo>();
        var lines = new List<RunLine>();
        var processes = new FakeProcesses
        {
            Capture = (start, _, _) =>
            {
                calls.Add(start);
                var result = start.ArgumentList[0] switch
                {
                    "apps" => FlyTest.Checked(start, FlyTest.Output(FlyTest.AppList)),
                    "auth" => FlyTest.Checked(start, FlyTest.Output()),
                    "buildx" => FlyTest.Output(JsonSerializer.Serialize(FlyTest.Sha)),
                    _ => throw new InvalidOperationException("Unexpected image capture")
                };
                return Task.FromResult(result);
            },
            Stream = (start, emit, _) =>
            {
                calls.Add(start);
                if (start.FileName == "docker")
                    File.WriteAllText(start.ArgumentList[start.ArgumentList.IndexOf("--metadata-file") + 1],
                        $$"""{"containerimage.digest":"{{FlyTest.Sha}}"}""");
                else
                    FlyTest.Checked(start, true);

                emit(new RunLine($"#1 FROM mcr.microsoft.com/dotnet/sdk@sha256:{new string('b', 64)}", false));
                if (method == "remote")
                    emit(new RunLine($"image: {FlyTest.Image.Reference}", false));

                return Task.FromResult(RunnerFixture.Success);
            }
        };
        var fly = new FlyMachines(processes, new FlyTest.Clock());

        var image = await fly.BuildImageAsync(repo, FlyTest.App, "test_v2.1", method != "local", lines.Add, default);

        await Assert.That(image).IsEqualTo(FlyTest.Image);
        var imageDirectory = Path.Combine(repo.Root, "artifacts", "runner", "images", "personal", "veloce-runner");
        var receipt = Directory.GetFiles(imageDirectory).Single();
        await Assert.That(Path.GetFileName(receipt)).StartsWith("20261204T1430220000000Z-");
        await Assert.That(Path.GetExtension(receipt)).IsEqualTo(".json");
        await Assert.That(await File.ReadAllTextAsync(receipt)).Contains(image.Reference);
        File.WriteAllText(Path.Combine(imageDirectory, "zz-invalid.json"), "not JSON");
        File.WriteAllText(Path.Combine(imageDirectory, "zzz.json.partial"),
            (await File.ReadAllTextAsync(receipt)).Replace(FlyTest.Sha, $"sha256:{new string('c', 64)}", StringComparison.Ordinal));
        var resolved = FlyMachines.ResolveImageWithStatus(repo, FlyTest.App, null);
        await Assert.That(resolved.Digest).IsEqualTo(image);
        await Assert.That(resolved.IsStale).IsFalse();
        RunnerFixture.Write(repo.Root, "tools/runner/engines.json", "changed");
        await Assert.That(FlyMachines.ResolveImageWithStatus(repo, FlyTest.App, null).IsStale).IsTrue();

        var tagged = "registry.fly.io/veloce-runner:test_v2.1";
        if (method == "local")
        {
            await Assert.That(calls.Count).IsEqualTo(3);
            await Assert.That(calls[1].ArgumentList.SequenceEqual(["auth", "docker"])).IsTrue();
            var args = calls[2].ArgumentList;
            await Assert.That(calls[2].FileName).IsEqualTo("docker");
            await Assert.That(args.SequenceEqual(["buildx", "build", "--platform", "linux/amd64", "--tag", tagged, "--push",
                "--provenance=false", "--sbom=false", "--metadata-file", args[10], "-f", "tools/runner/Dockerfile", repo.Root])).IsTrue();
        }
        else
        {
            await Assert.That(calls[1].WorkingDirectory).IsEqualTo(repo.Root);
            await Assert.That(calls[1].ArgumentList.SequenceEqual(["deploy", "--app", "veloce-runner", "--remote-only", "--build-only", "--push",
                "--dockerfile", "tools/runner/Dockerfile", "--image-label", "test_v2.1"])).IsTrue();
            await Assert.That(calls.Count).IsEqualTo(method == "remote" ? 2 : 4);
            if (method == "remote-fallback")
            {
                await Assert.That(calls[2].ArgumentList.SequenceEqual(["auth", "docker"])).IsTrue();
                await Assert.That(calls[3].ArgumentList.SequenceEqual(["buildx", "imagetools", "inspect", "--format", "{{json .Manifest.Digest}}", tagged])).IsTrue();
            }
        }

        await Assert.That(lines.Count).IsEqualTo(method == "remote" ? 2 : 1);
    }

    [Test]
    [Arguments("fly auth docker")]
    [Arguments("docker buildx build")]
    [Arguments("fly deploy")]
    [Arguments("docker buildx imagetools inspect")]
    public async Task FailedBuildNamesStageAndLeavesNoReceipt(string failedStage)
    {
        using var sandbox = new RunnerFixture();
        var fly = new FlyMachines(new FakeProcesses
        {
            Capture = (start, _, _) => Task.FromResult(start.ArgumentList[0] switch
            {
                "apps" => FlyTest.Checked(start, FlyTest.Output(FlyTest.AppList)),
                "auth" => FlyTest.Checked(start, FlyTest.Output(code: failedStage == "fly auth docker" ? 1 : 0)),
                "buildx" => FlyTest.Output(code: 1),
                _ => throw new InvalidOperationException("Unexpected image capture")
            }),
            Stream = (start, _, _) => Task.FromResult(new ChildExit(failedStage == "docker buildx imagetools inspect" ? 0 : 1, null, false))
        }, new FlyTest.Clock());
        var repo = new Repository(sandbox.Root);
        var remote = failedStage is "fly deploy" or "docker buildx imagetools inspect";

        await Assert.That(async () => await fly.BuildImageAsync(repo, FlyTest.App, "test", remote, _ => { }, default))
            .Throws<RunnerException>().WithMessageContaining(failedStage);
        await Assert.That(Directory.EnumerateFiles(sandbox.Root, "*", SearchOption.AllDirectories).Any()).IsFalse();
    }

    [Test]
    [Arguments("")]
    [Arguments(".hidden")]
    [Arguments("--flag")]
    [Arguments("bad:tag")]
    public async Task InvalidImageTagNeverCallsFly(string tag)
    {
        using var sandbox = new RunnerFixture();
        var fly = new FlyMachines(new FakeProcesses(), new FlyTest.Clock());
        await Assert.That(async () => await fly.BuildImageAsync(new Repository(sandbox.Root), FlyTest.App, tag, false, _ => { }, default))
            .Throws<UsageException>();
    }

    [Test]
    public async Task HostResolutionIsOfflineAndRejectsAnotherAppsDigest()
    {
        using var sandbox = new RunnerFixture();
        var fly = new FlyMachines(new FakeProcesses(), new FlyTest.Clock());
        var repo = new Repository(sandbox.Root);
        var target = new Target.Fly(FlyTest.App, new FlyVm(), new ImageDigest($"@{FlyTest.Sha}"));
        var host = await fly.ResolveAsync(target, repo, null, new OpeningSnapshot("unused", "unused"), default);

        await Assert.That(host.Profile.EngineRid).IsEqualTo("linux-x64");
        await Assert.That(host.Profile.Cores).IsEqualTo(16);
        await Assert.That(host.Profile.TargetKey).IsEqualTo("fly:performance-16x:iad");
        await Assert.That(host.Profile.RuntimeKey).IsEqualTo(FlyTest.Image.Reference);
        await Assert.That(() => FlyMachines.ResolveImage(repo, FlyTest.App, new ImageDigest($"registry.fly.io/other@{FlyTest.Sha}")))
            .Throws<UsageException>().WithMessageContaining("not in the registry");
        await Assert.That(() => FlyMachines.ResolveImage(repo, FlyTest.App, null)).Throws<UsageException>().WithMessageContaining("fly build-image");
    }

    [Test]
    [Arguments("nonzero", 1)]
    [Arguments("ambiguous", 3)]
    [Arguments("missing", 4)]
    [Arguments("contradictory-id", 1)]
    [Arguments("duplicate-name", 1)]
    public async Task StartReconcilesOnlyExactNameAndNeverRepeatsMachineRun(string scenario, int expectedLists)
    {
        var starts = new List<ProcessStartInfo>();
        var lists = 0;
        var clock = new FlyTest.Clock();
        var fly = FlyTest.Service((start, _) =>
        {
            if (start.ArgumentList[1] == "run")
            {
                starts.Add(start);
                return FlyTest.Output(scenario is "ambiguous" or "missing" ? "" : "Machine ID: my-machine\r\n", 1);
            }

            lists++;
            var unrelated = ("unrelated", FlyTest.Name + "-extra");
            if (scenario == "ambiguous" && lists == 1)
                return FlyTest.Output(code: 1, error: "temporary API error");

            return FlyTest.Output(scenario switch
            {
                "missing" => FlyTest.Machines(unrelated),
                "ambiguous" when lists < 3 => FlyTest.Machines(unrelated),
                "contradictory-id" => FlyTest.Machines(("different", FlyTest.Name)),
                "duplicate-name" => FlyTest.Machines(("my-machine", FlyTest.Name), ("other-machine", FlyTest.Name)),
                _ => FlyTest.Machines(unrelated, ("my-machine", FlyTest.Name))
            });
        }, clock);

        if (scenario is "nonzero" or "ambiguous")
        {
            var machine = await clock.DriveAsync(fly.StartAsync(FlyTest.Location, FlyTest.Name, default));
            await Assert.That(machine.Id).IsEqualTo("my-machine");
            await Assert.That(machine.Deadline).IsEqualTo(FlyTest.Now.AddSeconds(300));
        }
        else
        {
            var diagnostic = scenario switch { "missing" => "could not confirm", "contradictory-id" => "launch reported", _ => "multiple Machines" };
            await Assert.That(async () => await clock.DriveAsync(fly.StartAsync(FlyTest.Location, FlyTest.Name, default))).Throws<RunnerException>().WithMessageContaining(diagnostic);
        }

        await Assert.That(lists).IsEqualTo(expectedLists);
        await Assert.That(clock.Advances.Select(span => span.TotalSeconds).SequenceEqual(Enumerable.Range(0, expectedLists - 1).Select(i => (double)(1 << i)))).IsTrue();
        await Assert.That(starts.Single().ArgumentList.SequenceEqual(["machine", "run", "--app", "veloce-runner", "--name", FlyTest.Name,
            "--region", "iad", "--vm-size", "performance-16x", "--detach", "--rm", "--restart", "no", FlyTest.Image.Reference, "/bin/sleep", "300"])).IsTrue();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task SshWaitProbesWithBoundedBackoff(bool becomesReady)
    {
        var calls = new List<ProcessStartInfo>();
        var clock = new FlyTest.Clock();
        var fly = FlyTest.Service((start, _) =>
        {
            calls.Add(start);
            var succeeds = calls.Count == 1 || becomesReady && calls.Count == 4;
            return FlyTest.Output(code: succeeds ? 0 : 1);
        }, clock);

        if (becomesReady)
            await clock.DriveAsync(fly.WaitForSshAsync(FlyTest.App, FlyTest.Machine, default));
        else
            await Assert.That(async () => await clock.DriveAsync(fly.WaitForSshAsync(FlyTest.App, FlyTest.Machine, default)))
                .Throws<RunnerException>().WithMessageContaining("within 60 seconds");

        await Assert.That(calls[0].ArgumentList.SequenceEqual(["machine", "wait", "my-machine", "--app", "veloce-runner", "--state", "started", "--wait-timeout", "2m"])).IsTrue();
        await Assert.That(calls.Skip(1).All(call => call.ArgumentList.SequenceEqual(["ssh", "console", "--app", "veloce-runner",
            "--machine", "my-machine", "--quiet", "-C", "/bin/true"]))).IsTrue();
        var expected = becomesReady ? new[] { 1d, 2 } : [1d, 2, 4, 8, 16, 29];
        await Assert.That(clock.Advances.Select(span => span.TotalSeconds).SequenceEqual(expected)).IsTrue();
    }

    [Test]
    [Arguments("known", "destroy")]
    [Arguments("reconciled", "list,destroy")]
    [Arguments("already-gone", "list")]
    [Arguments("ambiguous-gone", "destroy,list")]
    [Arguments("still-present", "destroy,list")]
    public async Task DestroyReconcilesByNameAndRequiresConfirmedAbsence(string scenario, string commands)
    {
        var calls = new List<ProcessStartInfo>();
        var fly = FlyTest.Service((start, _) =>
        {
            calls.Add(start);
            return start.ArgumentList[1] == "destroy"
                ? FlyTest.Output(code: scenario is "ambiguous-gone" or "still-present" ? 1 : 0)
                : FlyTest.Output(scenario is "already-gone" or "ambiguous-gone" ? FlyTest.Machines(("unrelated", "app-machine"))
                    : FlyTest.Machines(("my-machine", FlyTest.Name)));
        });

        if (scenario == "still-present")
            await Assert.That(async () => await fly.DestroyOwnedAsync(FlyTest.App, FlyTest.Name, FlyTest.Machine, default))
                .Throws<RunnerException>().WithMessageContaining("just fly-cleanup --machine my-machine");
        else
            await fly.DestroyOwnedAsync(FlyTest.App, FlyTest.Name, scenario is "reconciled" or "already-gone" ? null : FlyTest.Machine, default);

        await Assert.That(string.Join(',', calls.Select(call => call.ArgumentList[1]))).IsEqualTo(commands);
        await Assert.That(calls.Where(call => call.ArgumentList[1] == "destroy").All(call =>
            call.ArgumentList.SequenceEqual(["machine", "destroy", "my-machine", "--app", "veloce-runner", "--force"]))).IsTrue();
    }

    [Test]
    public async Task StatusAndCleanupUseStrictOwnershipAndRecoveryGrace()
    {
        var id = RunId.Parse("20261204-143022-a1b2c3d4");
        var ready = FlyMachines.FormatOwnedMachineName(FlyTest.Now.AddMinutes(-5), id);
        var recovering = FlyMachines.FormatOwnedMachineName(FlyTest.Now.AddMinutes(-5).AddSeconds(1), id);
        var active = FlyTest.Name;
        var destroyed = new List<string>();
        var machineList = FlyTest.Machines(("active", active), ("not-owned", "custom-app-machine"), ("recovering", recovering),
            ("ready", ready), ("false-positive", ready + "extra"), ("noncanonical", ready.Insert("veloce-run-".Length, "0")),
            ("out-of-range", $"veloce-run-9999999999999-{id}"));
        var fly = FlyTest.Service((start, _) => start.ArgumentList[1] switch
        {
            "list" when start.ArgumentList[0] == "apps" => FlyTest.Output(FlyTest.AppList),
            "list" => FlyTest.Output(machineList),
            "destroy" => Destroy(start.ArgumentList[2]),
            _ => throw new InvalidOperationException("Unexpected cleanup call")
        });

        var status = await fly.StatusAsync(FlyTest.App, default);
        await Assert.That(status.Select(machine => machine.Id).SequenceEqual(["ready", "recovering", "active"])).IsTrue();
        var preview = await fly.CleanupAsync(FlyTest.App, null, all: false, dryRun: true, default);
        await Assert.That(preview.Single().Id).IsEqualTo("ready");
        await Assert.That(destroyed.Count).IsEqualTo(0);
        var previewAll = await fly.CleanupAsync(FlyTest.App, null, all: true, dryRun: true, default);
        await Assert.That(previewAll.Select(machine => machine.Id).SequenceEqual(["ready", "recovering", "active"])).IsTrue();
        await Assert.That(destroyed.Count).IsEqualTo(0);
        await Assert.That(async () => await fly.CleanupAsync(FlyTest.App, "active", all: true, dryRun: true, default))
            .Throws<UsageException>().WithMessageContaining("--all");
        var expired = await fly.CleanupAsync(FlyTest.App, null, all: false, dryRun: false, default);
        await Assert.That(expired.Single().Id).IsEqualTo("ready");
        await Assert.That(destroyed.SequenceEqual(["ready"])).IsTrue();
        await Assert.That(async () => await fly.CleanupAsync(FlyTest.App, "not-owned", all: false, dryRun: false, default))
            .Throws<RunnerException>().WithMessageContaining("not runner-owned");
        var selected = await fly.CleanupAsync(FlyTest.App, "active", all: false, dryRun: false, default);
        await Assert.That(selected.Single().Id).IsEqualTo("active");
        await Assert.That(destroyed.SequenceEqual(["ready", "active"])).IsTrue();
        await Assert.That(async () => await fly.StatusAsync(new FlyApp("other"), default)).Throws<RunnerException>().WithMessageContaining("organization 'other'");

        CapturedChild Destroy(string idText)
        {
            destroyed.Add(idText);
            return FlyTest.Output();
        }
    }
}

internal static class FlyTest
{
    public const string AppList = """[{"Name":"veloce-runner","Organization":{"Slug":"personal"}}]""";
    public const string Name = "veloce-run-1796394922-20261204-143022-a1b2c3d4";
    public static readonly FlyApp App = new();
    public static readonly DateTimeOffset Now = new(2026, 12, 4, 14, 30, 22, TimeSpan.Zero);
    public static readonly string Sha = $"sha256:{new string('a', 64)}";
    public static readonly ImageDigest Image = new($"registry.fly.io/veloce-runner@{Sha}");
    public static readonly FlyJobLocation Location = new(App, new FlyVm(), Image, 300);
    public static readonly RunnerMachine Machine = new("my-machine", Name, "started", "iad", Now.AddSeconds(300));

    public static string Machines(params (string Id, string Name)[] entries) => JsonSerializer.Serialize(entries.Select(entry =>
        new { id = entry.Id, name = entry.Name, instance_id = $"instance-for-{entry.Id}", state = "started", region = "iad" }));

    public static FlyMachines Service(Func<ProcessStartInfo, CancellationToken, CapturedChild> capture, Clock? clock = null) =>
        new(new FakeProcesses { Capture = (start, token, _) => Task.FromResult(Checked(start, capture(start, token))) }, clock ?? new Clock());

    public static CapturedChild Output(string stdout = "", int code = 0, string error = "") => new(new ChildExit(code, null, false), stdout, error);

    public static T Checked<T>(ProcessStartInfo start, T output)
    {
        if (start.FileName != "fly" || !start.Environment.TryGetValue("FLY_NO_PROMPT", out var noPrompt) || noPrompt != "1")
            throw new InvalidOperationException("Expected noninteractive fly subprocess");

        return output;
    }

    public sealed class Clock : TimeProvider
    {
        private readonly Lock sync = new();
        private readonly List<ScheduledTimer> timers = [];

        public DateTimeOffset UtcNow { get; set; } = Now;
        public List<TimeSpan> Advances { get; } = [];
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => UtcNow;
        public override long GetTimestamp() => UtcNow.Ticks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ScheduledTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        public async Task DriveAsync(Task task)
        {
            while (!task.IsCompleted)
            {
                if (!AdvanceToNextTimer())
                    await Task.Yield();
            }

            await task;
        }

        public async Task<T> DriveAsync<T>(Task<T> task)
        {
            await DriveAsync((Task)task);
            return await task;
        }

        private bool AdvanceToNextTimer()
        {
            List<ScheduledTimer> due;
            lock (sync)
            {
                var nextDue = timers.Where(timer => timer.DueAt is not null).Min(timer => timer.DueAt);
                if (nextDue is null)
                    return false;

                var step = nextDue.Value - UtcNow;
                if (step > TimeSpan.Zero)
                {
                    Advances.Add(step);
                    UtcNow = nextDue.Value;
                }

                due = [.. timers.Where(timer => timer.DueAt <= UtcNow)];
                foreach (var timer in due)
                    timer.DueAt = null;
            }

            foreach (var timer in due)
                timer.Fire();
            return true;
        }

        private void Update(ScheduledTimer timer, TimeSpan dueTime)
        {
            lock (sync)
            {
                if (!timers.Contains(timer))
                    timers.Add(timer);
                timer.DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : UtcNow + dueTime;
            }
        }

        private void Remove(ScheduledTimer timer)
        {
            lock (sync)
            {
                timer.DueAt = null;
                timers.Remove(timer);
            }
        }

        private sealed class ScheduledTimer(Clock clock, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset? DueAt { get; set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                clock.Update(this, dueTime);
                return true;
            }

            public void Fire() => callback(state);
            public void Dispose() => clock.Remove(this);
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
