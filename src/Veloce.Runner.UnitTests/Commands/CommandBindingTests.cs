using DotMake.CommandLine;
using Veloce.Runner.Commands;
using Veloce.Runner.Domain;
using Veloce.Runner.Providers.Aws;
using Veloce.Runner.Speed;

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
        await Assert.That(request.Play).IsEqualTo(PlayOptions.Create(timeControl, rounds, threads));
        await Assert.That(request.Sprt).IsEqualTo(new SprtRequest(
            mode == "gain" ? SprtBounds.Create(SprtMode.Gain, 0, 10) : SprtBounds.Create(SprtMode.Nonreg, -10, 0), Reuse: true));
    }

    [Test]
    [Arguments("sprt", 16)]
    [Arguments("sprt --hash 64", 64)]
    [Arguments("gauntlet --tc 1+0.01", 256)]
    [Arguments("gauntlet --tc 1+0.01 --hash 128", 128)]
    public async Task HashDefaultsPerCommandAndOverridesBind(string arguments, int megabytes)
    {
        var args = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var play = args[0] == "sprt"
            ? (await BindAsync<SprtCommand>(args)).BuildRequest().Play
            : (await BindAsync<GauntletCommand>(args)).BuildRequest().Play;

        await Assert.That(play.HashMegabytes).IsEqualTo(megabytes);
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
        await Assert.That(request.Sprt).IsEqualTo(new SprtRequest(SprtBounds.Create(SprtMode.Nonreg, -12.5m, 0), Reuse: false));
    }

    [Test]
    [Arguments("--machine", "c7a.16xlarge")]
    [Arguments("--image", "ami-0123456789abcdef0")]
    [Arguments("--max-seconds", "43200")]
    [Arguments("--ssh-cidr", "203.0.113.4/32")]
    public async Task ExplicitRemoteOnlyFlagsAreRejectedForLocalRuns(string option, string value)
    {
        var sprt = await BindAsync<SprtCommand>("sprt", option, value);
        var gauntlet = await BindAsync<GauntletCommand>("gauntlet", option, value);
        var benchSpeed = await BindAsync<BenchSpeedCommand>("bench-speed", option, value);
        var profile = await BindAsync<ProfileCommand>("profile", option, value);

        await Assert.That(() => sprt.BuildRequest()).Throws<UsageException>().WithMessageContaining("require --remote");
        await Assert.That(() => gauntlet.BuildRequest()).Throws<UsageException>().WithMessageContaining("require --remote");
        await Assert.That(() => benchSpeed.BuildRequest()).Throws<UsageException>().WithMessageContaining("require --remote");
        await Assert.That(() => profile.BuildRequest()).Throws<UsageException>().WithMessageContaining("require --remote");
    }

    [Test]
    public async Task RemoteDefaultsAndExplicitSettingsBind()
    {
        var defaults = (await BindAsync<SprtCommand>("sprt", "--remote")).BuildRequest();
        await Assert.That(defaults.Target).IsEqualTo(new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.Default, null)));

        const string image = "ami-0123456789abcdef0";
        const string cidr = "203.0.113.0/24";
        var custom = (await BindAsync<SprtCommand>("sprt", "--remote", "--machine", "hpc6a.48xlarge", "--image", image,
            "--max-seconds", "301", "--ssh-cidr", cidr, "--elo1", "5")).BuildRequest();
        await Assert.That(custom.Target).IsEqualTo(new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch("hpc6a.48xlarge"), AmiId.Parse(image),
            LeaseLifetime.FromSeconds(301), SshCidr.Parse(cidr))));
        await Assert.That(custom.Sprt).IsEqualTo(new SprtRequest(SprtBounds.Create(SprtMode.Gain, 0, 5), Reuse: true));
    }

    [Test]
    [Arguments("--machine", "t3.medium")]
    [Arguments("--image", "ami-invalid")]
    [Arguments("--max-seconds", "43201")]
    [Arguments("--ssh-cidr", "0.0.0.0/0")]
    public async Task RejectsInvalidRemoteOptions(string option, string value)
    {
        var sprt = await BindAsync<SprtCommand>("sprt", "--remote", option, value);
        await Assert.That(() => sprt.BuildRequest()).Throws<UsageException>();
    }

    [Test]
    public async Task GauntletAliasDefaultsAndRosterSettingsBind()
    {
        var defaults = (await BindAsync<GauntletCommand>("gauntlet", "--tc", "120+1")).BuildRequest();
        await Assert.That(defaults.Play).IsEqualTo(PlayOptions.Create("120+1", 100, 1, null, 256));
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
        await Assert.That(custom.Play).IsEqualTo(PlayOptions.Create("10+0.1", 40, 2, null, 256));
        await Assert.That(custom.Roster.File).IsEqualTo("a b.json");
        await Assert.That(custom.Roster.LocalOpponentsDirectory).IsEqualTo("opponents");
        await Assert.That(custom.Roster.EngineFilters.SequenceEqual(["first", "Second Rated"])).IsTrue();
        await Assert.That(custom.Roster.MinElo).IsEqualTo(1500m);
        await Assert.That(custom.Roster.MaxElo).IsEqualTo(2200m);
        await Assert.That(custom.Roster.AnchorMode).IsEqualTo(AnchorMode.Fixed);
        await Assert.That(custom.Roster.Simulations).IsEqualTo(50);
    }

    [Test]
    [Arguments("c7a.16xlarge", "100+0.83")]
    public async Task GauntletDefaultsToTheCcrlBlitzTimeControlOfACalibratedMachine(string machine, string timeControl)
    {
        var request = (await BindAsync<GauntletCommand>("gauntlet", "--remote", "--machine", machine)).BuildRequest();
        await Assert.That(request.Play).IsEqualTo(PlayOptions.Create(timeControl, 100, 1, null, 256));
    }

    [Test]
    [Arguments("", "Local gauntlets have")]
    [Arguments("--remote --machine hpc6a.48xlarge", "hpc6a.48xlarge has")]
    public async Task GauntletWithoutTcRejectsUncalibratedTargets(string arguments, string subject)
    {
        var command = await BindAsync<GauntletCommand>(["gauntlet", .. arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries)]);
        await Assert.That(() => command.BuildRequest()).Throws<UsageException>()
            .WithMessageContaining($"{subject} no CCRL Blitz calibration. Pass --tc");
    }

    [Test]
    [Arguments("--tc 120+1", "120+1")]
    [Arguments("--remote --machine hpc6a.48xlarge --tc 90+0.75", "90+0.75")]
    [Arguments("--remote --machine c7a.16xlarge --tc 10+0.1", "10+0.1")]
    public async Task ExplicitTcOverridesTheGauntletDefaultOnAnyTarget(string arguments, string timeControl)
    {
        var request = (await BindAsync<GauntletCommand>(["gauntlet", .. arguments.Split(' ')])).BuildRequest();
        await Assert.That(request.Play.TimeControl).IsEqualTo(TimeControl.Parse(timeControl));
    }

    [Test]
    public async Task RemoteGauntletRejectsLocalOpponentsBeforeAskingForACalibration()
    {
        var command = await BindAsync<GauntletCommand>("gauntlet", "--remote", "--machine", "hpc6a.48xlarge", "--opponents-dir", "local");
        await Assert.That(() => command.BuildRequest()).Throws<UsageException>().WithMessage("--opponents-dir cannot be used with --remote.");
    }

    [Test]
    [Arguments("sprt", "--aws")]
    [Arguments("aws", "status")]
    public async Task AwsSpellingIsGone(string command, string argument) =>
        await Assert.That(Cli.Parse<RootCommand>([command, argument]).ParseResult.Errors.Count).IsGreaterThan(0);

    [Test]
    public async Task AdminCommandsAndHiddenWorkerBind()
    {
        await BindAsync<RootCommand>();
        await BindAsync<RemoteCommand>("remote");
        var defaultBuild = await BindAsync<RemoteBuildImageCommand>("remote", "build-image");
        await Assert.That(defaultBuild.SshCidr).IsNull();
        var build = await BindAsync<RemoteBuildImageCommand>("remote", "build-image", "--ssh-cidr", "203.0.113.4/32");
        await Assert.That(build.SshCidr).IsEqualTo("203.0.113.4/32");
        await BindAsync<RemoteStatusCommand>("remote", "status");
        var defaultCleanup = await BindAsync<RemoteCleanupCommand>("remote", "cleanup");
        await Assert.That(defaultCleanup.GetScope()).IsEqualTo(new RemoteCleanup.Expired());
        await Assert.That(defaultCleanup.DryRun).IsFalse();
        const string instance = "i-0123456789abcdef0";
        var cleanup = await BindAsync<RemoteCleanupCommand>("remote", "cleanup", "--instance", instance, "--dry-run");
        await Assert.That(cleanup.GetScope()).IsEqualTo(new RemoteCleanup.One(instance));
        await Assert.That(cleanup.DryRun).IsTrue();
        var cleanupAll = await BindAsync<RemoteCleanupCommand>("remote", "cleanup", "--all");
        await Assert.That(cleanupAll.GetScope()).IsEqualTo(new RemoteCleanup.All());
        var conflict = await BindAsync<RemoteCleanupCommand>("remote", "cleanup", "--all", "--instance", instance);
        await Assert.That(() => conflict.GetScope()).Throws<UsageException>();
        const string runId = "20261204-121212-abcdef01";
        var worker = await BindAsync<ImageWorkerCommand>("__execute", runId);
        await Assert.That(worker.RunId).IsEqualTo(runId);
        await Assert.That(Cli.Parse<RootCommand>(["__execute", runId]).ParseResult.CommandResult.Command.Hidden).IsTrue();
        await BindAsync<ImageBooksCommand>("__install-books");
        await Assert.That(Cli.Parse<RootCommand>(["__install-books"]).ParseResult.CommandResult.Command.Hidden).IsTrue();
    }

    [Test]
    public async Task SprtBookDefaultsToTheCatalogAndBindsByIdOrFileName()
    {
        await Assert.That((await BindAsync<SprtCommand>("sprt")).BuildRequest().Book).IsEqualTo(OpeningBooks.Sprt);
        await Assert.That((await BindAsync<SprtCommand>("sprt", "--book", "8moves")).BuildRequest().Book).IsEqualTo(OpeningBooks.EightMoves.Book);
        var remote = (await BindAsync<SprtCommand>("sprt", "--remote", "--book", "8moves_v3.pgn")).BuildRequest();
        await Assert.That(remote.Book).IsEqualTo(OpeningBooks.EightMoves.Book);
        await Assert.That(remote.Target is Target.Remote).IsTrue();

        var unknown = await BindAsync<SprtCommand>("sprt", "--book", "missing.epd");
        await Assert.That(() => unknown.BuildRequest()).Throws<UsageException>()
            .WithMessageContaining("Unknown opening book 'missing.epd'. Known books: 8moves (8moves_v3.pgn), uho (UHO_Lichess_4852_v1.epd).");
        await Assert.That(Cli.Parse<RootCommand>(["gauntlet", "--book", "uho"]).ParseResult.Errors.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task PonderIsOffByDefaultAndBindsForSprtAndMatchButNotGauntlet()
    {
        await Assert.That((await BindAsync<SprtCommand>("sprt")).BuildRequest().Ponder).IsFalse();
        await Assert.That((await BindAsync<SprtCommand>("sprt", "--ponder")).BuildRequest().Ponder).IsTrue();
        await Assert.That((await BindAsync<MatchCommand>("match", "--rounds", "10", "--ponder")).BuildRequest().Ponder).IsTrue();
        await Assert.That(Cli.Parse<RootCommand>(["gauntlet", "--ponder"]).ParseResult.Errors.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task MatchRequiresRoundsAndSharesEverySprtDefault()
    {
        await Assert.That(Cli.Parse<RootCommand>(["match"]).ParseResult.Errors.Count).IsGreaterThan(0);
        var match = (await BindAsync<MatchCommand>("match", "--rounds", "500")).BuildRequest();
        var sprt = (await BindAsync<SprtCommand>("sprt", "--rounds", "500")).BuildRequest();
        await Assert.That(match.Sprt).IsNull();
        await Assert.That(match with { Sprt = sprt.Sprt }).IsEqualTo(sprt);
        await Assert.That(sprt.Book.Token).IsEqualTo(OpeningBooks.UhoLichess.Book.Token);

        var custom = (await BindAsync<MatchCommand>("match", "--rounds", "5000", "--book", "8moves", "--remote", "--dirty",
            "--machine", "c7a.16xlarge")).BuildRequest();
        await Assert.That(custom.Play.Rounds).IsEqualTo(5000);
        await Assert.That(custom.Book).IsEqualTo(OpeningBooks.EightMoves.Book);
        await Assert.That(custom.Source).IsEqualTo(SourcePolicy.Dirty);
        await Assert.That(custom.Target).IsEqualTo(new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch("c7a.16xlarge"), null, LeaseLifetime.Default, null)));
    }

    [Test]
    [Arguments("--mode", "nonreg")]
    [Arguments("--elo0", "-5")]
    [Arguments("--elo1", "5")]
    [Arguments("--no-reuse", null)]
    public async Task MatchRejectsSprtOnlyOptions(string option, string? value) =>
        await Assert.That(Cli.Parse<RootCommand>(value is null ? ["match", "--rounds", "10", option] : ["match", "--rounds", "10", option, value])
            .ParseResult.Errors.Count).IsGreaterThan(0);

    [Test]
    [Arguments(null)]
    [Arguments("20261210-171204-5be1a9c2")]
    public async Task StatusTakesAnOptionalRunId(string? runId)
    {
        var command = await BindAsync<StatusCommand>(runId is null ? ["status"] : ["status", runId]);

        await Assert.That(command.RunId).IsEqualTo(runId);
    }

    [Test]
    public async Task StatusHelpShowsTheRunIdAsOptional()
    {
        var output = new StringWriter();

        await Cli.RunAsync<RootCommand>(["status", "--help"], new CliSettings { Output = output });

        var row = output.ToString().Split('\n').Single(line => line.TrimStart().StartsWith("<run-id>", StringComparison.Ordinal));
        await Assert.That(row).DoesNotContain("[required]");
    }

    [Test]
    public async Task BenchSpeedAndProfileBindDefaultsPositionalArgsAndThreads()
    {
        var defaultCompare = (await BindAsync<BenchSpeedCommand>("bench-speed")).BuildRequest();
        await Assert.That(defaultCompare.Runs).IsEqualTo(9);
        await Assert.That(defaultCompare.Workload).IsEqualTo(new SpeedWorkload.Bench());
        await Assert.That(defaultCompare.Target is Target.Local).IsTrue();

        var customCompare = (await BindAsync<BenchSpeedCommand>("bench-speed", "15")).BuildRequest();
        await Assert.That(customCompare.Runs).IsEqualTo(15);
        await Assert.That(customCompare.Workload).IsEqualTo(new SpeedWorkload.Bench());

        var threaded = (await BindAsync<BenchSpeedCommand>("bench-speed", "--threads", "2", "5")).BuildRequest();
        await Assert.That(threaded.Runs).IsEqualTo(5);
        await Assert.That(threaded.Workload).IsEqualTo(new SpeedWorkload.Threaded(2));

        var defaultProfile = (await BindAsync<ProfileCommand>("profile")).BuildRequest();
        await Assert.That(defaultProfile.Depth).IsEqualTo(12);
        await Assert.That(defaultProfile.Target is Target.Local).IsTrue();

        var customProfile = (await BindAsync<ProfileCommand>("profile", "9")).BuildRequest();
        await Assert.That(customProfile.Depth).IsEqualTo(9);

        var zeroRuns = await BindAsync<BenchSpeedCommand>("bench-speed", "0");
        await Assert.That(() => zeroRuns.BuildRequest()).Throws<UsageException>();
        var zeroThreads = await BindAsync<BenchSpeedCommand>("bench-speed", "--threads", "0");
        await Assert.That(() => zeroThreads.BuildRequest()).Throws<UsageException>();
        var zeroDepth = await BindAsync<ProfileCommand>("profile", "0");
        await Assert.That(() => zeroDepth.BuildRequest()).Throws<UsageException>();
    }

    [Test]
    public async Task RemoteSpeedCommandsDefaultToThirtyMinuteLeaseAndAllowOverrides()
    {
        var expectedDefault = new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.SpeedDefault, null));
        var remoteCompare = (await BindAsync<BenchSpeedCommand>("bench-speed", "--remote")).BuildRequest();
        var remoteProfile = (await BindAsync<ProfileCommand>("profile", "--remote")).BuildRequest();
        var customProfile = (await BindAsync<ProfileCommand>("profile", "10", "--remote", "--max-seconds", "900")).BuildRequest();

        await Assert.That(remoteCompare.Target).IsEqualTo(expectedDefault);
        await Assert.That(remoteProfile.Target).IsEqualTo(expectedDefault);
        await Assert.That(customProfile.Depth).IsEqualTo(10);
        await Assert.That(customProfile.Target)
            .IsEqualTo(new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.FromSeconds(900), null)));
    }

    [Test]
    [Arguments("bench-speed", "<runs>")]
    [Arguments("profile", "<depth>")]
    public async Task SpeedCommandHelpShowsPositionalArgumentAsOptional(string command, string token)
    {
        var output = new StringWriter();

        await Cli.RunAsync<RootCommand>([command, "--help"], new CliSettings { Output = output });

        var row = output.ToString().Split('\n').Single(line => line.TrimStart().StartsWith(token, StringComparison.Ordinal));
        await Assert.That(row).DoesNotContain("[required]");
    }

    [Test]
    public async Task SpsaDefaultsToTheSprtGameSettingsOnOneThreadAndSixtyThousandGames()
    {
        var request = (await BindAsync<SpsaCommand>("spsa")).BuildRequest();
        var sprt = (await BindAsync<SprtCommand>("sprt")).BuildRequest();

        await Assert.That((request.TimeControl, request.HashMegabytes, request.Book))
            .IsEqualTo((sprt.Play.TimeControl, sprt.Play.HashMegabytes, sprt.Book));
        await Assert.That((request.Games, request.BatchPairs, request.LearningRate, request.Seed, request.Concurrency, request.Source))
            .IsEqualTo((60_000, 8, 0.002, (ulong?)null, (int?)null, SourcePolicy.Clean));
        await Assert.That(request.Only.IsEmpty && request.Starts.IsEmpty).IsTrue();
        await Assert.That(request.Target is Target.Local).IsTrue();
        await Assert.That(Cli.Parse<RootCommand>(["spsa", "--engine-threads", "2"]).ParseResult.Errors.Count).IsGreaterThan(0);
        await Assert.That(Cli.Parse<RootCommand>(["spsa", "--rounds", "10"]).ParseResult.Errors.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task SpsaBindsItsTuningAndGameOptions()
    {
        var request = (await BindAsync<SpsaCommand>("spsa", "--dirty", "--games", "64", "--batch-pairs", "4", "--learning-rate", "0.05",
            "--seed", "18446744073709551615", "--only", "Tune_ReverseFutilityMargin", "--only", "Tune_FutilityMargin",
            "--start", "Tune_ReverseFutilityMargin=300", "--start", "Tune_FutilityMargin=-5", "--concurrency", "6", "--tc", "1+0.01",
            "--hash", "8", "--book", "8moves")).BuildRequest();

        await Assert.That((request.Source, request.Games, request.BatchPairs, request.LearningRate, request.Seed, request.Concurrency))
            .IsEqualTo((SourcePolicy.Dirty, 64, 4, 0.05, (ulong?)ulong.MaxValue, (int?)6));
        await Assert.That(request.Only.SequenceEqual(["Tune_ReverseFutilityMargin", "Tune_FutilityMargin"])).IsTrue();
        await Assert.That(request.Starts.SequenceEqual([new("Tune_ReverseFutilityMargin", 300), new("Tune_FutilityMargin", -5)])).IsTrue();
        await Assert.That((request.TimeControl, request.HashMegabytes, request.Book))
            .IsEqualTo((TimeControl.Parse("1+0.01"), 8, OpeningBooks.EightMoves.Book));
    }

    [Test]
    [Arguments("--games", "63", "--games must be a positive even number")]
    [Arguments("--games", "0", "--games must be a positive even number")]
    [Arguments("--batch-pairs", "0", "--batch-pairs must be at least 1")]
    [Arguments("--learning-rate", "0", "--learning-rate must be positive")]
    [Arguments("--hash", "0", "Hash must be between")]
    [Arguments("--tc", "fast", "Invalid fastchess time control")]
    [Arguments("--start", "Tune_ReverseFutilityMargin", "Invalid --start 'Tune_ReverseFutilityMargin'. Use NAME=VALUE")]
    [Arguments("--start", "Tune_ReverseFutilityMargin=high", "Invalid --start")]
    [Arguments("--book", "missing.epd", "Unknown opening book")]
    [Arguments("--machine", "c7a.16xlarge", "require --remote")]
    public async Task SpsaRejectsSettingsItCannotPlay(string option, string value, string message)
    {
        var command = await BindAsync<SpsaCommand>("spsa", option, value);

        await Assert.That(() => command.BuildRequest()).Throws<UsageException>().WithMessageContaining(message);
    }

    [Test]
    public async Task RemoteSpsaDefaultsToAFiveHourLeaseAndAllowsOverrides()
    {
        var defaults = (await BindAsync<SpsaCommand>("spsa", "--remote")).BuildRequest();
        var custom = (await BindAsync<SpsaCommand>("spsa", "--remote", "--max-seconds", "7200", "--machine", "hpc6a.48xlarge")).BuildRequest();
        var resumed = (await BindAsync<SpsaResumeCommand>("spsa", "resume", "20261218-101500-1a2b3c4d", "--remote")).BuildRequest();

        await Assert.That(defaults.Target).IsEqualTo(new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.SpsaDefault, null)));
        await Assert.That(((Target.Remote)defaults.Target).Spec.LeaseSeconds).IsEqualTo(18_000);
        await Assert.That(custom.Target).IsEqualTo(
            new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch("hpc6a.48xlarge"), null, LeaseLifetime.FromSeconds(7200), null)));
        await Assert.That(resumed.Target).IsEqualTo(defaults.Target);
    }

    [Test]
    public async Task SpsaResumeTakesARunIdATargetAndANewCapButNoTuningSettings()
    {
        var plain = (await BindAsync<SpsaResumeCommand>("spsa", "resume", "20261218-101500-1a2b3c4d")).BuildRequest();
        var extended = (await BindAsync<SpsaResumeCommand>("spsa", "resume", "20261218-101500-1a2b3c4d", "--games", "80000", "--concurrency", "12"))
            .BuildRequest();
        var malformed = await BindAsync<SpsaResumeCommand>("spsa", "resume", "latest");
        var odd = await BindAsync<SpsaResumeCommand>("spsa", "resume", "20261218-101500-1a2b3c4d", "--games", "7");

        await Assert.That((plain.Id, plain.Games, plain.Concurrency, plain.Target is Target.Local))
            .IsEqualTo((RunId.Parse("20261218-101500-1a2b3c4d"), (int?)null, (int?)null, true));
        await Assert.That((extended.Games, extended.Concurrency)).IsEqualTo(((int?)80_000, (int?)12));
        await Assert.That(() => malformed.BuildRequest()).Throws<UsageException>().WithMessageContaining("Invalid run ID: 'latest'");
        await Assert.That(() => odd.BuildRequest()).Throws<UsageException>().WithMessageContaining("--games must be a positive even number");
        await Assert.That(Cli.Parse<RootCommand>(["spsa", "resume"]).ParseResult.Errors.Count).IsGreaterThan(0);
        foreach (var setting in new[] { "--learning-rate", "--batch-pairs", "--seed", "--tc", "--hash", "--only", "--start", "--book" })
            await Assert.That(Cli.Parse<RootCommand>(["spsa", "resume", "20261218-101500-1a2b3c4d", setting, "1"]).ParseResult.Errors.Count)
                .IsGreaterThan(0);
        await Assert.That(Cli.Parse<RootCommand>(["spsa", "resume", "20261218-101500-1a2b3c4d", "--dirty"]).ParseResult.Errors.Count).IsGreaterThan(0);
    }

    private static async Task<T> BindAsync<T>(params string[] args) where T : class
    {
        var result = Cli.Parse<RootCommand>(args);
        await Assert.That(string.Join('\n', result.ParseResult.Errors.Select(error => error.Message))).IsEqualTo("");
        await Assert.That(result.IsCalled<T>()).IsTrue();
        return result.Bind<T>();
    }
}
