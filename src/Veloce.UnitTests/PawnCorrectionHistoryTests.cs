using ChessLite.Parsing;
using ChessLite.State;
using Veloce.Engine;
using Veloce.Search;
using Veloce.Search.Transposition;

namespace Veloce.UnitTests;

public class PawnCorrectionHistoryTests
{
    private static readonly Position Middlegame = Fen.Parse("r2q1rk1/3n1pb1/pp1p1np1/3Pp2p/2P5/1N2BP2/PP1QB1PP/R4RK1 w - - 1 15");
    private static readonly Position SamePawnsOtherPieces = Fen.Parse("r4rk1/3n1pb1/pp1p1np1/3Pp2p/2P5/1N3P2/PP1QB1PP/R4RK1 w - - 1 15");
    private static readonly Position OtherPawns = Fen.Parse("r2q1rk1/3n1pb1/pp1p1np1/3P3p/2P1p3/1N2BP2/PP1QB1PP/R4RK1 w - - 1 15");
    private static readonly Position BlackToMove = Fen.Parse("r2q1rk1/3n1pb1/pp1p1np1/3Pp2p/2P5/1N2BP2/PP1QB1PP/R4RK1 b - - 1 15");

    [Test]
    public async Task Correct_Fresh_ReturnsRawEval()
    {
        await Assert.That(new PawnCorrectionHistory().Correct(Middlegame, 37)).IsEqualTo(37);
    }

    [Test]
    public async Task Update_ExactScoreAboveEval_RaisesSamePawnStructureForSideToMove()
    {
        var corrections = new PawnCorrectionHistory();

        corrections.Update(Middlegame, depth: 15, rawEval: 0, bestScore: 100, TranspositionBound.Exact);

        await Assert.That(corrections.Correct(Middlegame, 0)).IsEqualTo(6);
        await Assert.That(corrections.Correct(SamePawnsOtherPieces, 0)).IsEqualTo(6);
        await Assert.That(corrections.Correct(OtherPawns, 0)).IsEqualTo(0);
        await Assert.That(corrections.Correct(BlackToMove, 0)).IsEqualTo(0);
    }

    [Test]
    public async Task Update_ShallowDepth_WeighsLess()
    {
        var corrections = new PawnCorrectionHistory();

        corrections.Update(Middlegame, depth: 1, rawEval: 0, bestScore: -256, TranspositionBound.Exact);

        await Assert.That(corrections.Correct(Middlegame, 0)).IsEqualTo(-2);
    }

    [Test]
    public async Task Update_LowerBoundBelowEval_LeavesCorrection()
    {
        var corrections = new PawnCorrectionHistory();

        corrections.Update(Middlegame, depth: 15, rawEval: 0, bestScore: -50, TranspositionBound.Lower);

        await Assert.That(corrections.Correct(Middlegame, 0)).IsEqualTo(0);
    }

    [Test]
    public async Task Update_UpperBoundAboveEval_LeavesCorrection()
    {
        var corrections = new PawnCorrectionHistory();

        corrections.Update(Middlegame, depth: 15, rawEval: 0, bestScore: 50, TranspositionBound.Upper);

        await Assert.That(corrections.Correct(Middlegame, 0)).IsEqualTo(0);
    }

    [Test]
    [Arguments(Score.Mate - 10)]
    [Arguments(-Score.Mate + 10)]
    [Arguments(Score.TablebaseWin - 10)]
    [Arguments(-Score.TablebaseWin + 10)]
    public async Task Update_MateOrTablebaseScore_LeavesCorrection(int bestScore)
    {
        var corrections = new PawnCorrectionHistory();

        corrections.Update(Middlegame, depth: 15, rawEval: 0, bestScore, TranspositionBound.Exact);

        await Assert.That(corrections.Correct(Middlegame, 0)).IsEqualTo(0);
    }

    [Test]
    public async Task Update_RepeatedLargeErrors_CapsCorrection()
    {
        var corrections = new PawnCorrectionHistory();

        for (var i = 0; i < 1_000; i++)
        {
            corrections.Update(Middlegame, depth: 20, rawEval: 0, bestScore: 5_000, TranspositionBound.Exact);
        }

        await Assert.That(corrections.Correct(Middlegame, 0)).IsEqualTo(32);
    }

    [Test]
    public async Task Clear_AfterUpdate_RestoresRawEval()
    {
        var corrections = new PawnCorrectionHistory();
        corrections.Update(Middlegame, depth: 15, rawEval: 0, bestScore: 100, TranspositionBound.Exact);

        corrections.Clear();

        await Assert.That(corrections.Correct(Middlegame, 0)).IsEqualTo(0);
    }
}
