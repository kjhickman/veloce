using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Fly;
using Veloce.Runner.Processes;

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
        var fly = provider.GetRequiredService<FlyMachines>();
        await Assert.That(ReferenceEquals(provider.GetRequiredService<IFlyAdmin>(), fly)).IsTrue();
        await Assert.That(ReferenceEquals(provider.GetRequiredService<IFlyHostProvider>(), fly)).IsTrue();
        var protocol = provider.GetRequiredService<RemoteJobProtocol>();
        await Assert.That(ReferenceEquals(provider.GetRequiredService<IRemoteWorkerProtocol>(), protocol)).IsTrue();
    }

    [Test]
    public async Task PackagedRosterSelectsLooseAndFixedAnchorsAndEloBands()
    {
        var roster = await OpponentRoster.LoadAsync(Path.Combine(RunnerFixture.FindRepositoryRoot(), "tools", "runner", "engines.json"), default);
        (string Id, decimal Rating, decimal? Uncertainty)[] expected =
        [
            ("pulse-1-6-1", 1514, 10.7m),
            ("goldfish-1-13-0", 1982, 9.2m),
            ("topple-0-2-1", 2439, 7.7m),
            ("blunder-8-5-5", 2695, 5.6m),
            ("topple-0-7-0", 2825, 10.7m)
        ];

        await Assert.That(roster.CcrlList).IsEqualTo("40/15");
        await Assert.That(roster.CcrlSnapshot).IsEqualTo("2024-11-16");
        await Assert.That(roster.Engines.Select(engine => (engine.Id, engine.Rating, engine.Uncertainty)).SequenceEqual(expected)).IsTrue();
        var looseAnchors = roster.Select(new RosterSelection(), 1);
        await Assert.That(looseAnchors.Engines.SequenceEqual(roster.Engines)).IsTrue();
        var fixedAnchors = roster.Select(new RosterSelection(anchorMode: AnchorMode.Fixed), 1);
        await Assert.That(fixedAnchors.Engines.SequenceEqual(roster.Engines)).IsTrue();
        var band = roster.Select(new RosterSelection(minElo: 1982, maxElo: 2695), 1);
        await Assert.That(band.Engines.Select(engine => engine.Id).SequenceEqual(["goldfish-1-13-0", "topple-0-2-1", "blunder-8-5-5"])).IsTrue();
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
        var match = new MatchPlan.Sprt(RunnerFixture.Schedule(), new string('a', 64), SprtBounds.Create(SprtMode.Gain));
        var job = new PreparedJob(RunId.Parse(RunName), match, engines);
        var bundle = await RemoteJobProtocol.PackAsync(job, sandbox.Root, default);
        File.Move(bundle, Path.Combine(work, $"{RunName}.1.tar.gz.partial"));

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
    public async Task JustfileKeepsTheLegacySprtRecipesAndExposesFlyCommands()
    {
        var repo = RunnerFixture.FindRepositoryRoot();
        var justfile = await File.ReadAllTextAsync(Path.Combine(repo, "justfile"));
        string[] recipes =
        [
            "sprt", "sprt-rounds rounds", "sprt-threads threads=\"4\"", "sprt-tc tc=\"10+0.1\"",
            "sprt-nonreg", "sprt-nonreg-tc tc=\"10+0.1\"", "sprt-nonreg-threads threads=\"4\"",
            "sprt-dirty", "sprt-dirty-rounds rounds", "sprt-dirty-nonreg", "sprt-dirty-nonreg-rounds rounds",
            "sprt-dirty-threads threads=\"4\"", "sprt-dirty-rounds-threads rounds threads=\"4\"", "sprt-dirty-nonreg-threads threads=\"4\"",
            "sprt-fly *args", "sprt-dirty-fly *args", "sprt-nonreg-fly *args", "sprt-dirty-nonreg-fly *args",
            "gauntlet *args", "gauntlet-fly *args", "fly-build-image *args", "fly-status *args", "fly-cleanup *args"
        ];

        await Assert.That(File.Exists(Path.Combine(repo, "scripts", "sprt.ps1"))).IsFalse();
        await Assert.That(justfile.Contains("sprt.ps1", StringComparison.Ordinal)).IsFalse();
        foreach (var recipe in recipes)
            await Assert.That(justfile).Contains($"\n{recipe}:\n");
    }

    private static Task<CapturedChild> RemoteScriptAsync(string workRoot, string worker, params string[] args)
    {
        var script = Path.Combine(RunnerFixture.FindRepositoryRoot(), "tools", "runner", "remote-job.sh");
        var start = new ProcessStartInfo(script);
        start.Environment["VELOCE_WORK_ROOT"] = workRoot;
        start.Environment["VELOCE_WORKER_BIN"] = worker;
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        return new ChildProcesses().CaptureAsync(start, default);
    }
}
