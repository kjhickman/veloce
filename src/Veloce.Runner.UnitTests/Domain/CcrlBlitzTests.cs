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
}
