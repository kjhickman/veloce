using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using Veloce.Runner.Aws;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Integration;

public class RunnerIntegrationTests
{
    private const string RunName = "20261204-121212-abcdef01";

    [Test]
    public async Task ProductionServicesResolveWithTheirDefaultOptions()
    {
        var services = new ServiceCollection();
        Program.RegisterServices(services);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        await Assert.That(provider.GetRequiredService<TournamentRunner>()).IsNotNull();
        await Assert.That(provider.GetRequiredService<OpeningBookStore>()).IsNotNull();
        await Assert.That(provider.GetRequiredService<IAwsHostProvider>() is AwsHosts).IsTrue();
        await Assert.That(provider.GetRequiredService<RunnerImages>()).IsNotNull();
        await Assert.That(provider.GetRequiredService<Ec2Leases>()).IsNotNull();
        var protocol = provider.GetRequiredService<RemoteJobProtocol>();
        await Assert.That(ReferenceEquals(provider.GetRequiredService<IRemoteWorkerProtocol>(), protocol)).IsTrue();
    }

    [Test]
    public async Task PackagedRosterLoadsAndSelectsLooseAndFixedAnchors()
    {
        var roster = await OpponentRoster.LoadAsync(Path.Combine(RunnerFixture.FindRepositoryRoot(), "tools", "runner", "engines.json"), default);

        await Assert.That(roster.Engines.Length).IsGreaterThan(0);
        var looseAnchors = roster.Select(new RosterSelection(), 1);
        await Assert.That(looseAnchors.Engines.SequenceEqual(roster.Engines)).IsTrue();
        var fixedAnchors = roster.Select(new RosterSelection(anchorMode: AnchorMode.Fixed), 1);
        await Assert.That(fixedAnchors.Engines.SequenceEqual(roster.Engines)).IsTrue();
        var band = roster.Select(new RosterSelection(minElo: 3000, maxElo: 3300), 1);
        await Assert.That(band.Engines.All(engine => engine.Rating is >= 3000 and <= 3300)).IsTrue();
        await Assert.That(band.Engines.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task PackagedRosterIsFiveBlitzEnginesSpanningTheVeloceBand()
    {
        var roster = await OpponentRoster.LoadAsync(Path.Combine(RunnerFixture.FindRepositoryRoot(), "tools", "runner", "engines.json"), default);
        var enabled = roster.Select(new RosterSelection(), 1).Engines;

        await Assert.That(roster.CcrlList).IsEqualTo("Blitz");
        await Assert.That(enabled.Length).IsEqualTo(5);
        await Assert.That(enabled.All(engine => engine.SupportsHash && engine.Rating >= 3000)).IsTrue();
        await Assert.That(enabled.Count(engine => engine.Rating < 3300)).IsGreaterThanOrEqualTo(2);
        await Assert.That(enabled.Count(engine => engine.Rating > 3300)).IsGreaterThanOrEqualTo(2);
    }

    [Test]
    public async Task RemoteScriptStagesABundleAndExecutesOnlyOnce()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
            return;

        using var sandbox = new RunnerFixture();
        var work = Directory.CreateDirectory(Path.Combine(sandbox.Root, "work root")).FullName;
        var worker = RunnerFixture.Write(sandbox.Root, "stub worker", "#!/bin/bash\nprintf '%s\\n' \"$@\" >> invocation.txt\n");
        File.SetUnixFileMode(worker, (UnixFileMode)0x1ed);
        var engines = Path.Combine(sandbox.Root, "published engines");
        RunnerFixture.Write(engines, "candidate/Veloce.Uci", "candidate");
        RunnerFixture.Write(engines, "baseline/Veloce.Uci", "baseline");
        var match = new MatchPlan.HeadToHead(RunnerFixture.Schedule(), RunnerFixture.Book(), SprtBounds.Create(SprtMode.Gain));
        var job = new PreparedJob(RunId.Parse(RunName), match, engines);
        using var bundle = await RemoteJobProtocol.PackAsync(job, default);
        File.Copy(bundle.Path, Path.Combine(work, $"{RunName}.1.tar.gz.partial"));

        var stage = await RemoteScriptAsync(work, worker, "stage", RunName, "1");
        await Assert.That(stage.StandardError).IsEqualTo("");
        await Assert.That(stage.Exit.Code).IsEqualTo(0);
        var published = Path.Combine(work, RunName);
        var descriptor = Path.Combine(published, "job.json");
        var candidate = Path.Combine(published, "engines", "candidate", "Veloce.Uci");
        await Assert.That(File.Exists(descriptor)).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(candidate)).IsEqualTo("candidate");
        await Assert.That(File.GetUnixFileMode(candidate)).IsEqualTo((UnixFileMode)0x1ed);

        var repeatUpload = RunnerFixture.Write(work, $"{RunName}.2.tar.gz.partial", "not an archive");
        var repeat = await RemoteScriptAsync(work, worker, "stage", RunName, "2");
        await Assert.That(repeat.Exit.Code).IsEqualTo(0);
        await Assert.That(File.Exists(repeatUpload)).IsFalse();
        await Assert.That(Directory.EnumerateFileSystemEntries(work).Select(Path.GetFileName).Single()).IsEqualTo(RunName);

        var run = await RemoteScriptAsync(work, worker, "run", RunName);
        var duplicate = await RemoteScriptAsync(work, worker, "run", RunName);
        await Assert.That(run.Exit.Code).IsEqualTo(0);
        await Assert.That(duplicate.Exit.Code).IsNotEqualTo(0);
        await Assert.That(Directory.Exists(Path.Combine(published, ".claimed"))).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(published, "invocation.txt"))).IsEqualTo($"__execute\n{RunName}\n");
    }

    [Test]
    [Arguments("../escape", TarEntryType.RegularFile)]
    [Arguments("/etc/passwd", TarEntryType.RegularFile)]
    [Arguments("symbolic", TarEntryType.SymbolicLink)]
    [Arguments("hard", TarEntryType.HardLink)]
    [Arguments("pipe", TarEntryType.Fifo)]
    public async Task RemoteScriptRejectsUnsafeArchiveEntries(string name, TarEntryType type)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
            return;

        using var sandbox = new RunnerFixture();
        var path = Path.Combine(sandbox.Root, $"{RunName}.1.tar.gz.partial");
        await using (var file = File.Create(path))
        await using (var compressed = new GZipStream(file, CompressionLevel.Fastest))
        await using (var tar = new TarWriter(compressed))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "job.json"));
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "engines/candidate/Veloce.Uci"));
            var entry = new PaxTarEntry(type, name);
            if (type is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                entry.LinkName = "job.json";
            tar.WriteEntry(entry);
        }

        var stage = await RemoteScriptAsync(sandbox.Root, "/bin/false", "stage", RunName, "1");
        await Assert.That(stage.Exit.Code).IsEqualTo(1);
        await Assert.That(Directory.EnumerateFileSystemEntries(sandbox.Root).Any()).IsFalse();
    }

    [Test]
    [Arguments(0, 0, 0, 0, false)]
    [Arguments(5, 0, 0, 0, false)]
    [Arguments(1, 0, 0, 1, false)]
    [Arguments(0, 17, 4, 17, true)]
    [Arguments(0, 0, 4, 0, true)]
    public async Task ClaimedRunStopsOnlyStageWatchdogAndPreservesWorkerExit(int stop, int worker, int post, int expected, bool warning)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
            return;

        using var sandbox = new RunnerFixture();
        var job = Path.Combine(sandbox.Root, RunName);
        RunnerFixture.Write(job, "job.json", "{}");
        var recorder = RunnerFixture.Write(sandbox.Root, "record", "#!/bin/bash\nprintf '%s\\n' \"$1:$2\" >> \"$WATCHDOG_LOG\"\nexit \"$3\"\n");
        var workerStub = RunnerFixture.Write(sandbox.Root, "worker", $"#!/bin/bash\nprintf '%s\\n' 'worker' >> \"$WATCHDOG_LOG\"\nexit {worker}\n");
        File.SetUnixFileMode(recorder, (UnixFileMode)0x1ed);
        File.SetUnixFileMode(workerStub, (UnixFileMode)0x1ed);
        var log = Path.Combine(sandbox.Root, "watchdog.log");

        var start = RemoteScript(sandbox.Root, workerStub, "run", RunName);
        start.Environment["PATH"] = $"{sandbox.Root}{Path.PathSeparator}{start.Environment["PATH"]}";
        start.Environment["WATCHDOG_LOG"] = log;
        start.Environment["VELOCE_DISABLE_WATCHDOG"] = "0";
        start.Environment["VELOCE_STAGE_STOP_CMD"] = $"record stop veloce-stage-watchdog.timer {stop}";
        start.Environment["VELOCE_POST_JOB_CMD"] = $"record post veloce-post-job {post}";
        var result = await new ChildProcesses().CaptureAsync(start, default);

        await Assert.That(result.Exit.Code).IsEqualTo(expected);
        await Assert.That(result.StandardError.Contains("Cannot arm the post-job shutdown timer", StringComparison.Ordinal)).IsEqualTo(warning);
        var calls = stop is 0 or 5 ? new[] { "stop:veloce-stage-watchdog.timer", "worker", "post:veloce-post-job" } : ["stop:veloce-stage-watchdog.timer"];
        await Assert.That((await File.ReadAllLinesAsync(log)).SequenceEqual(calls)).IsTrue();
        await Assert.That(Directory.Exists(Path.Combine(job, ".claimed"))).IsTrue();
    }

    private static Task<CapturedChild> RemoteScriptAsync(string workRoot, string worker, params string[] args) =>
        new ChildProcesses().CaptureAsync(RemoteScript(workRoot, worker, args), default);

    private static ProcessStartInfo RemoteScript(string workRoot, string worker, params string[] args)
    {
        var script = Path.Combine(RunnerFixture.FindRepositoryRoot(), "tools", "runner", "remote-job.sh");
        var start = new ProcessStartInfo(script);
        start.Environment["VELOCE_WORK_ROOT"] = workRoot;
        start.Environment["VELOCE_WORKER_BIN"] = worker;
        start.Environment["VELOCE_DISABLE_WATCHDOG"] = "1";
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        return start;
    }
}
