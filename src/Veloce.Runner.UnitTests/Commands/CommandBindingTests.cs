using DotMake.CommandLine;
using Veloce.Runner.Commands;
using Veloce.Runner.Domain;

namespace Veloce.Runner.UnitTests.Commands;

[NotInParallel]
public class CommandBindingTests
{
    static CommandBindingTests() => Cli.Ext.ConfigureServices(Program.RegisterServices);

    [Test]
    [Arguments("", false, "gain", 10000, 1, "5+0.05")]
    [Arguments("--rounds 200", false, "gain", 200, 1, "5+0.05")]
    [Arguments("--engine-threads 4", false, "gain", 10000, 4, "5+0.05")]
    [Arguments("--tc 10+0.1", false, "gain", 10000, 1, "10+0.1")]
    [Arguments("--mode nonreg", false, "nonreg", 10000, 1, "5+0.05")]
    [Arguments("--mode nonreg --tc 10+0.1", false, "nonreg", 10000, 1, "10+0.1")]
    [Arguments("--mode nonreg --engine-threads 4", false, "nonreg", 10000, 4, "5+0.05")]
    [Arguments("--dirty", true, "gain", 10000, 1, "5+0.05")]
    [Arguments("--dirty --rounds 200", true, "gain", 200, 1, "5+0.05")]
    [Arguments("--dirty --mode nonreg", true, "nonreg", 10000, 1, "5+0.05")]
    [Arguments("--dirty --mode nonreg --rounds 200", true, "nonreg", 200, 1, "5+0.05")]
    [Arguments("--dirty --engine-threads 4", true, "gain", 10000, 4, "5+0.05")]
    [Arguments("--dirty --rounds 200 --engine-threads 4", true, "gain", 200, 4, "5+0.05")]
    [Arguments("--dirty --mode nonreg --engine-threads 4", true, "nonreg", 10000, 4, "5+0.05")]
    public async Task BindsEveryLegacyJustSprtRecipe(string arguments, bool dirty, string mode, int rounds, int threads, string timeControl)
    {
        var args = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var command = await BindAsync<SprtCommand>(["sprt", .. args]);
        var request = command.BuildRequest();

        await Assert.That(request.Source).IsEqualTo(dirty ? SourcePolicy.Dirty : SourcePolicy.Clean);
        await Assert.That(request.Target is Target.Local).IsTrue();
        await Assert.That(request.Reuse).IsTrue();
        await Assert.That(request.Play).IsEqualTo(PlayOptions.Create(timeControl, rounds, threads));
        await Assert.That(request.Bounds).IsEqualTo(mode == "gain" ? SprtBounds.Create(SprtMode.Gain, 0, 10) : SprtBounds.Create(SprtMode.Nonreg, -10, 0));
    }

    [Test]
    [Arguments("--threads")]
    [Arguments("--engine-threads")]
    public async Task ThreadAliasesAndSprtBoundsBind(string alias)
    {
        var command = await BindAsync<SprtCommand>("sprt", alias, "10", "--mode", "nonreg", "--elo0", "-12.5", "--no-reuse", "--concurrency", "3");
        var request = command.BuildRequest();
        await Assert.That(request.Play.EngineThreads).IsEqualTo(10);
        await Assert.That(request.Play.Concurrency).IsEqualTo(3);
        await Assert.That(request.Bounds).IsEqualTo(SprtBounds.Create(SprtMode.Nonreg, -12.5m, 0));
        await Assert.That(request.Reuse).IsFalse();
    }

    [Test]
    [Arguments("--region", "iad")]
    [Arguments("--vm-size", "performance-16x")]
    [Arguments("--image", "any")]
    [Arguments("--max-seconds", "43200")]
    [Arguments("--app", "veloce-runner")]
    [Arguments("--org", "personal")]
    public async Task ExplicitFlyOnlyFlagsAreRejectedForLocalRuns(string option, string value)
    {
        var sprt = await BindAsync<SprtCommand>("sprt", option, value);
        var gauntlet = await BindAsync<GauntletCommand>("gauntlet", option, value);

        await Assert.That(() => sprt.BuildRequest()).Throws<UsageException>();
        await Assert.That(() => gauntlet.BuildRequest()).Throws<UsageException>();
    }

    [Test]
    public async Task FlyDefaultsAndExplicitSettingsBind()
    {
        var defaults = (await BindAsync<SprtCommand>("sprt", "--fly")).BuildRequest();
        await Assert.That(defaults.Target).IsEqualTo(new Target.Fly(new FlyApp("personal", "veloce-runner"), new FlyVm("performance-16x", "iad"), maxSeconds: 43200));

        var image = $"registry.fly.io/test-app@sha256:{new string('a', 64)}";
        var custom = (await BindAsync<SprtCommand>("sprt", "--fly", "--region", "lax", "--vm-size", "performance-8x", "--app", "test-app",
            "--org", "test-org", "--image", image, "--max-seconds", "301", "--elo1", "5")).BuildRequest();
        await Assert.That(custom.Target).IsEqualTo(new Target.Fly(new FlyApp("test-org", "test-app"), new FlyVm("performance-8x", "lax"), new ImageDigest(image), 301));
        await Assert.That(custom.Bounds).IsEqualTo(SprtBounds.Create(SprtMode.Gain, 0, 5));
    }

    [Test]
    public async Task GauntletAliasDefaultsAndRosterSettingsBind()
    {
        var defaults = (await BindAsync<GauntletCommand>("gauntlet")).BuildRequest();
        await Assert.That(defaults.Play).IsEqualTo(PlayOptions.Create("10+0.1", 100));
        await Assert.That(defaults.Roster.File).IsNull();
        await Assert.That(defaults.Roster.LocalOpponentsDirectory).IsNull();
        await Assert.That(defaults.Roster.EngineFilters.IsEmpty).IsTrue();
        await Assert.That(defaults.Roster.MinElo).IsNull();
        await Assert.That(defaults.Roster.MaxElo).IsNull();
        await Assert.That(defaults.Roster.AnchorMode).IsEqualTo(AnchorMode.Loose);
        await Assert.That(defaults.Roster.Simulations).IsEqualTo(1000);

        var custom = (await BindAsync<GauntletCommand>("elo", "--dirty", "--roster", "a b.json", "--opponents-dir", "opponents",
            "--engines", "first", "Second Rated", "--min-elo", "1500", "--max-elo", "2200", "--fixed-anchors", "--simulations", "50",
            "--rounds", "40", "--threads", "2", "--tc", "10+0.1")).BuildRequest();
        await Assert.That(custom.Source).IsEqualTo(SourcePolicy.Dirty);
        await Assert.That(custom.Play).IsEqualTo(PlayOptions.Create("10+0.1", 40, 2));
        await Assert.That(custom.Roster.File).IsEqualTo("a b.json");
        await Assert.That(custom.Roster.LocalOpponentsDirectory).IsEqualTo("opponents");
        await Assert.That(custom.Roster.EngineFilters.SequenceEqual(["first", "Second Rated"])).IsTrue();
        await Assert.That(custom.Roster.MinElo).IsEqualTo(1500m);
        await Assert.That(custom.Roster.MaxElo).IsEqualTo(2200m);
        await Assert.That(custom.Roster.AnchorMode).IsEqualTo(AnchorMode.Fixed);
        await Assert.That(custom.Roster.Simulations).IsEqualTo(50);
    }

    [Test]
    public async Task FlyGauntletRejectsLocalOpponents()
    {
        var command = await BindAsync<GauntletCommand>("gauntlet", "--fly", "--opponents-dir", "local");
        await Assert.That(() => command.BuildRequest()).Throws<UsageException>();
    }

    [Test]
    public async Task AdminCommandsAndHiddenWorkerBind()
    {
        await BindAsync<RootCommand>();
        await BindAsync<FlyCommand>("fly");
        var defaultBuild = await BindAsync<BuildImageCommand>("fly", "build-image");
        await Assert.That(defaultBuild.GetApp()).IsEqualTo(new FlyApp("personal", "veloce-runner"));
        await Assert.That(defaultBuild.Tag).IsEqualTo("runner");
        await Assert.That(defaultBuild.Remote).IsFalse();
        var build = await BindAsync<BuildImageCommand>("fly", "build-image", "--tag", "next", "--remote");
        await Assert.That(build.Tag).IsEqualTo("next");
        await Assert.That(build.Remote).IsTrue();
        var status = await BindAsync<FlyStatusCommand>("fly", "status", "--app", "test-app", "--org", "test-org");
        await Assert.That(status.GetApp()).IsEqualTo(new FlyApp("test-org", "test-app"));
        var defaultCleanup = await BindAsync<FlyCleanupCommand>("fly", "cleanup");
        await Assert.That(defaultCleanup.Machine).IsNull();
        await Assert.That(defaultCleanup.All).IsFalse();
        await Assert.That(defaultCleanup.DryRun).IsFalse();
        var cleanup = await BindAsync<FlyCleanupCommand>("fly", "cleanup", "--machine", "abc123", "--dry-run");
        await Assert.That(cleanup.Machine).IsEqualTo("abc123");
        await Assert.That(cleanup.All).IsFalse();
        await Assert.That(cleanup.DryRun).IsTrue();
        var cleanupAll = await BindAsync<FlyCleanupCommand>("fly", "cleanup", "--all", "--dry-run");
        await Assert.That(cleanupAll.All).IsTrue();
        await Assert.That(cleanupAll.DryRun).IsTrue();
        const string runId = "20261204-121212-abcdef01";
        var worker = await BindAsync<ImageWorkerCommand>("__execute", runId);
        await Assert.That(worker.RunId).IsEqualTo(runId);
        await Assert.That(Cli.Parse<RootCommand>(["__execute", runId]).ParseResult.CommandResult.Command.Hidden).IsTrue();
    }

    private static async Task<T> BindAsync<T>(params string[] args) where T : class
    {
        var result = Cli.Parse<RootCommand>(args);
        await Assert.That(string.Join('\n', result.ParseResult.Errors.Select(error => error.Message))).IsEqualTo("");
        await Assert.That(result.IsCalled<T>()).IsTrue();
        return result.Bind<T>();
    }
}
