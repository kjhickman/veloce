using Veloce.Runner.Domain;

namespace Veloce.Runner.UnitTests.Domain;

public class CcrlBlitzTests
{
    [Test]
    [Arguments(2054, "120+1")]
    [Arguments(1714, "100+0.83")]
    [Arguments(1423, "83+0.69")]
    public async Task EquivalentScalesTwoMinutesPlusOneByTheBenchRatio(int benchMilliseconds, string timeControl) =>
        await Assert.That(CcrlBlitz.Equivalent(benchMilliseconds).Value).IsEqualTo(timeControl);

    [Test]
    public async Task DefaultTimeControlScalesToACalibratedRemoteMachine() =>
        await Assert.That(CcrlBlitz.DefaultTimeControl(new Target.Remote(new TestRemoteSpec("calibrated", 1714))).Value).IsEqualTo("100+0.83");

    [Test]
    public async Task DefaultTimeControlNamesAnUncalibratedRemoteMachineAndTheFlagThatPicksAnother() =>
        await Assert.That(() => CcrlBlitz.DefaultTimeControl(new Target.Remote(new TestRemoteSpec("uncalibrated")))).Throws<UsageException>()
            .WithMessageContaining("uncalibrated has no CCRL Blitz calibration. Pass --tc, choose a calibrated --machine");

    [Test]
    public async Task DefaultTimeControlRequiresAnExplicitTimeControlLocally() =>
        await Assert.That(() => CcrlBlitz.DefaultTimeControl(new Target.Local())).Throws<UsageException>()
            .WithMessageContaining("Local gauntlets have no CCRL Blitz calibration. Pass --tc");
}
