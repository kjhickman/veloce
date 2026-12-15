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
        await Assert.That(() => new MatchSchedule(tc, -1, 1, 1, 16)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new MatchSchedule(tc, 1, 0, 1, 16)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new MatchSchedule(tc, 1, 1, 0, 16)).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Arguments(0)]
    [Arguments(16385)]
    public async Task HashSizesOutsideTheEngineRangeAreRejected(int megabytes)
    {
        var tc = TimeControl.Parse("5");

        await Assert.That(() => PlayOptions.Create("5", 1, 1, null, megabytes)).Throws<UsageException>();
        await Assert.That(() => new MatchSchedule(tc, 1, 1, 1, megabytes)).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task PlayOptionsKeepTheRequestedHashSize()
    {
        var options = PlayOptions.Create("120+1", 100, 1, null, 256);

        await Assert.That(options.HashMegabytes).IsEqualTo(256);
        await Assert.That(PlayOptions.Create("5", 1).HashMegabytes).IsEqualTo(16);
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
    public async Task TargetMatchRoutesEachKindToItsOwnArm()
    {
        var remote = new Target.Remote(new TestRemoteSpec("remote-machine"));

        await Assert.That(new Target.Local().Match(local: _ => "local", remote: target => target.Spec.MachineName)).IsEqualTo("local");
        await Assert.That(remote.Match(local: _ => "local", remote: target => target.Spec.MachineName)).IsEqualTo("remote-machine");
    }

    [Test]
    public async Task RemoteResourcesDescribeThemselvesWithoutEmptyOrRepeatedParts()
    {
        var deadline = new DateTimeOffset(2026, 12, 6, 15, 15, 30, TimeSpan.Zero);

        await Assert.That(new RemoteResource("Instance", "i-1", "lease-name", "running", "big us-east-2a", deadline).Describe())
            .IsEqualTo("Instance i-1 lease-name running big us-east-2a 2026-12-06T15:15:30.0000000+00:00");
        await Assert.That(new RemoteResource("Schedule", "lease-name", "lease-name", "", "", deadline).Describe())
            .IsEqualTo("Schedule lease-name 2026-12-06T15:15:30.0000000+00:00");
        await Assert.That(new RemoteResource("Volume", "vol-1", "", "available", "", null).Describe()).IsEqualTo("Volume vol-1 available unknown-deadline");
    }

    [Test]
    [Arguments("203.0.113.0/24")]
    [Arguments("203.0.113.7/32")]
    [Arguments("128.0.0.0/1")]
    public async Task AcceptsCanonicalIpv4Cidr(string value) => await Assert.That(SshCidr.Parse(value).Value).IsEqualTo(value);

    [Test]
    [Arguments("203.0.113.9/24")]
    [Arguments("0.0.0.0/0")]
    [Arguments("203.0.113.9/33")]
    [Arguments("203.0.113.9/032")]
    [Arguments("203.0.113.09/32")]
    [Arguments("203.0.113.9")]
    [Arguments("2001:db8::/32")]
    [Arguments("203.0.113.9/32 ")]
    public async Task RejectsNonCanonicalOrUnrestrictedSshCidr(string value) =>
        await Assert.That(() => SshCidr.Parse(value)).Throws<UsageException>();

    [Test]
    [Arguments(16, 1, 15)]
    [Arguments(16, 4, 3)]
    [Arguments(6, 4, 1)]
    [Arguments(1, 4, 1)]
    [Arguments(0, 0, 1)]
    [Arguments(6, -1, 5)]
    public async Task AutomaticConcurrencyReservesOneCoreAndFitsWholeGames(int cores, int threads, int concurrency) =>
        await Assert.That(ConcurrencyPolicy.Compute(cores, threads, ponder: false)).IsEqualTo(concurrency);

    [Test]
    [Arguments(16, 1, 7)]
    [Arguments(64, 1, 31)]
    [Arguments(16, 4, 1)]
    [Arguments(2, 1, 1)]
    public async Task PonderingHalvesAutomaticConcurrencyBecauseBothEnginesOfAGameSearch(int cores, int threads, int concurrency) =>
        await Assert.That(ConcurrencyPolicy.Compute(cores, threads, ponder: true)).IsEqualTo(concurrency);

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
