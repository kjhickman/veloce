using Veloce.Engine;
using Veloce.Uci;

namespace Veloce.UnitTests;

public class UciOptionTests
{
    [Test]
    [Arguments("0", 1)]
    [Arguments("3", 3)]
    [Arguments("99", 4)]
    public async Task SpinOption_Apply_ClampsToLimits(string value, int expected)
    {
        int? applied = null;
        var option = new SpinOption("Test", 1, 1, 4, (_, parsed) => applied = parsed);

        option.Apply(new VeloceEngine(), value);

        await Assert.That(applied).IsEqualTo(expected);
    }

    [Test]
    public async Task SpinOption_Apply_IgnoresNonNumericValue()
    {
        int? applied = null;
        var option = new SpinOption("Test", 1, 1, 4, (_, parsed) => applied = parsed);

        option.Apply(new VeloceEngine(), "many");

        await Assert.That(applied).IsNull();
    }
}
