using Veloce.Engine;
using Veloce.Search;

namespace Veloce.UnitTests;

public class ScoreTests
{
    [Test]
    [Arguments(99_999, 1)]
    [Arguments(99_997, 2)]
    [Arguments(99_501, 250)]
    [Arguments(-99_998, -1)]
    [Arguments(-100_000, 0)]
    public async Task MateIn_ForMateScore_CountsMovesForSideToMove(int value, int expectedMateIn)
    {
        await Assert.That(new Score(value).MateIn).IsEqualTo(expectedMateIn);
    }

    [Test]
    [Arguments(0)]
    [Arguments(250)]
    [Arguments(99_000)]
    [Arguments(-99_000)]
    public async Task MateIn_ForCentipawnScore_IsNull(int value)
    {
        await Assert.That(new Score(value).MateIn).IsNull();
    }

    [Test]
    [Arguments(Score.TablebaseWin)]
    [Arguments(Score.TablebaseWin - Negamax.MaxSearchPly)]
    [Arguments(-Score.TablebaseWin)]
    [Arguments(-Score.TablebaseWin + Negamax.MaxSearchPly)]
    public async Task MateIn_ForTablebaseScore_IsNull(int value)
    {
        await Assert.That(new Score(value).MateIn).IsNull();
    }
}
