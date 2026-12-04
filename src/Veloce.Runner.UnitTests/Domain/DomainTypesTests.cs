using Veloce.Runner.Domain;

namespace Veloce.Runner.UnitTests.Domain;

public class DomainTypesTests
{
    [Test]
    [Arguments(false, 0, 10)]
    [Arguments(true, -10, 0)]
    public async Task SprtBoundsUseModeDefaults(bool nonreg, int lower, int upper)
    {
        var bounds = SprtBounds.Create(nonreg ? SprtMode.Nonreg : SprtMode.Gain);

        await Assert.That(bounds.Elo0).IsEqualTo((decimal)lower);
        await Assert.That(bounds.Elo1).IsEqualTo((decimal)upper);
        await Assert.That(bounds.Alpha).IsEqualTo(0.05m);
        await Assert.That(bounds.Beta).IsEqualTo(0.05m);
        await Assert.That(bounds.Model).IsEqualTo("normalized");
    }

    [Test]
    public async Task SprtBoundsAllowIndependentOverrides()
    {
        var gain = SprtBounds.Create(SprtMode.Gain, elo1: 5);
        var nonreg = SprtBounds.Create(SprtMode.Nonreg, elo0: -5);

        await Assert.That((gain.Elo0, gain.Elo1)).IsEqualTo((0m, 5m));
        await Assert.That((nonreg.Elo0, nonreg.Elo1)).IsEqualTo((-5m, 0m));
    }

    [Test]
    public async Task SprtBoundsRejectReversedEqualAndUnknownValues()
    {
        await Assert.That(() => SprtBounds.Create(SprtMode.Gain, 5, 0)).Throws<UsageException>();
        await Assert.That(() => SprtBounds.Create(SprtMode.Nonreg, 0, 0)).Throws<UsageException>();
        await Assert.That(() => SprtBounds.Create((SprtMode)99)).Throws<UsageException>();
    }

    [Test]
    [Arguments("5")]
    [Arguments("5+0.05")]
    [Arguments("40/60+0.6")]
    [Arguments("40/1:9.65+0.1")]
    [Arguments("0+0.02s")]
    [Arguments("inf/0:12")]
    [Arguments("2e-2")]
    public async Task PlayOptionsAcceptTimedFastchessControls(string input)
    {
        var options = PlayOptions.Create(input, 20, 4, 3);

        await Assert.That(options.TimeControl.Value).IsEqualTo(input);
        await Assert.That(options.Rounds).IsEqualTo(20);
        await Assert.That(options.EngineThreads).IsEqualTo(4);
        await Assert.That(options.Concurrency).IsEqualTo(3);
    }

    [Test]
    [Arguments(0, 0)]
    [Arguments(-1, -3)]
    public async Task PlayOptionsClampThreadsAndTreatNonpositiveConcurrencyAsAuto(int threads, int concurrency)
    {
        var options = PlayOptions.Create("5", 1, threads, concurrency);

        await Assert.That(options.EngineThreads).IsEqualTo(1);
        await Assert.That(options.Concurrency).IsNull();
    }

    [Test]
    [Arguments("")]
    [Arguments("infinite")]
    [Arguments("0")]
    [Arguments("0+0.0001")]
    [Arguments("0/1")]
    [Arguments("40/")]
    [Arguments("1:")]
    [Arguments("1:2:3")]
    [Arguments("5 +0.1")]
    [Arguments("5+0.1\n")]
    [Arguments("-5+0.1")]
    [Arguments("5+-0.1")]
    [Arguments("5+0,1")]
    [Arguments("5+")]
    [Arguments("5+1+2")]
    [Arguments("9223372036854775807")]
    public async Task PlayOptionsRejectInvalidTimeControls(string input) =>
        await Assert.That(() => PlayOptions.Create(input, 1)).Throws<UsageException>();

    [Test]
    public async Task RequestsAndResolvedSchedulesRejectInvalidCounts()
    {
        var tc = TimeControl.Parse("5");

        await Assert.That(() => PlayOptions.Create("5", 0)).Throws<UsageException>();
        await Assert.That(() => new MatchSchedule(tc, -1, 1, 1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new MatchSchedule(tc, 1, 0, 1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new MatchSchedule(tc, 1, 1, 0)).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task RosterSelectionRequiresOrderedEloBoundsAndPositiveSimulations()
    {
        var singleRating = new RosterSelection(minElo: 2300, maxElo: 2300);

        await Assert.That(singleRating.Simulations).IsEqualTo(1000);
        await Assert.That(() => new RosterSelection(minElo: 2, maxElo: 1)).Throws<UsageException>();
        await Assert.That(() => new RosterSelection(simulations: 0)).Throws<UsageException>();
    }

    [Test]
    [Arguments("shared-cpu-1x", 1)]
    [Arguments("shared-cpu-8x", 8)]
    [Arguments("performance-6x", 6)]
    [Arguments("performance-14x", 14)]
    [Arguments("performance-16x", 16)]
    public async Task FlyVmUsesThePresetCpuCount(string preset, int cpus)
    {
        var vm = new FlyVm(preset, "ord");

        await Assert.That(vm.Preset).IsEqualTo(preset);
        await Assert.That(vm.VirtualCpus).IsEqualTo(cpus);
        await Assert.That(vm.Region).IsEqualTo("ord");
    }

    [Test]
    [Arguments("performance")]
    [Arguments("performance-01x")]
    [Arguments("performance-3x")]
    [Arguments("performance-18x")]
    [Arguments("shared-cpu-16x")]
    [Arguments("shared-cpu-3x")]
    public async Task FlyVmRejectsUnknownOrAmbiguousPresets(string preset) =>
        await Assert.That(() => new FlyVm(preset)).Throws<UsageException>();

    [Test]
    public async Task FlyTargetUsesPersonalPerformanceMachineAndEnforcesWatchdogMinimum()
    {
        var target = new Target.Fly(new FlyApp(), new FlyVm());

        await Assert.That((target.App.Organization, target.App.Name)).IsEqualTo(("personal", "veloce-runner"));
        await Assert.That((target.Vm.Preset, target.Vm.VirtualCpus, target.Vm.Region)).IsEqualTo(("performance-16x", 16, "iad"));
        await Assert.That(target.MaxSeconds).IsEqualTo(43_200);
        await Assert.That(new Target.Fly(target.App, target.Vm, maxSeconds: 300).MaxSeconds).IsEqualTo(300);
        await Assert.That(() => new Target.Fly(target.App, target.Vm, maxSeconds: 299)).Throws<UsageException>();
    }

    [Test]
    public async Task FlyNamesRejectUnsafePathAndArgumentText()
    {
        await Assert.That(() => new FlyApp(organization: "")).Throws<UsageException>();
        await Assert.That(() => new FlyApp(organization: "../personal")).Throws<UsageException>();
        await Assert.That(() => new FlyApp(name: "--org")).Throws<UsageException>();
        await Assert.That(() => new FlyVm(region: "IAD")).Throws<UsageException>();
    }

    [Test]
    public async Task FlyImagesAllowOnlyPinnedDigests()
    {
        var digest = "@sha256:" + new string('a', 64);
        var reference = "registry.fly.io/veloce-runner" + digest;

        await Assert.That(new ImageDigest(digest).Reference).IsEqualTo(digest);
        await Assert.That(new ImageDigest(reference).Reference).IsEqualTo(reference);
        await Assert.That(() => new ImageDigest("registry.fly.io/veloce-runner:latest")).Throws<UsageException>();
        await Assert.That(() => new ImageDigest("other.example/veloce-runner" + digest)).Throws<UsageException>();
        await Assert.That(() => new ImageDigest("registry.fly.io/../" + digest)).Throws<UsageException>();
        await Assert.That(() => new ImageDigest("@sha256:abc123")).Throws<UsageException>();
    }

    [Test]
    [Arguments(16, 1, 15)]
    [Arguments(16, 4, 3)]
    [Arguments(6, 4, 1)]
    [Arguments(1, 4, 1)]
    [Arguments(0, 0, 1)]
    [Arguments(6, -1, 5)]
    public async Task AutomaticConcurrencyReservesOneCoreAndFitsWholeGames(int cores, int threads, int concurrency) =>
        await Assert.That(ConcurrencyPolicy.Compute(cores, threads)).IsEqualTo(concurrency);

    [Test]
    public async Task RunIdsAreSafeTimestampedNames()
    {
        var id = RunId.New();

        await Assert.That(RunId.Parse(id.Value)).IsEqualTo(id);
        await Assert.That(RunId.Parse("20260228-235959-0123abcd").Value).IsEqualTo("20260228-235959-0123abcd");
    }

    [Test]
    [Arguments("20260230-000000-0123abcd")]
    [Arguments("20261204-240000-0123abcd")]
    [Arguments("20261204-000000-0123ABCD")]
    [Arguments("20261204-000000-0123abc")]
    [Arguments("20261204-000000-0123ab/d")]
    public async Task RunIdsRejectInvalidTimestampOrSuffix(string input) =>
        await Assert.That(() => RunId.Parse(input)).Throws<UsageException>();
}
