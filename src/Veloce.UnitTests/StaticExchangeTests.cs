using ChessLite;
using ChessLite.Parsing;
using Veloce.Search;

namespace Veloce.UnitTests;

public class StaticExchangeTests
{
    [Test]
    [Arguments(0, true)]
    [Arguments(200, true)]
    [Arguments(201, false)]
    public async Task SeeGe_PawnTakesDefendedKnight_WinsKnightForPawn(int threshold, bool expected)
    {
        await Assert.That(SeeGe("4k3/8/4p3/3n4/4P3/8/8/4K3 w - - 0 1", "e4d5", threshold)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(0, false)]
    [Arguments(-799, false)]
    [Arguments(-800, true)]
    public async Task SeeGe_QueenTakesPawnDefendedByPawn_LosesQueenForPawn(int threshold, bool expected)
    {
        await Assert.That(SeeGe("4k3/8/2p5/3p4/8/8/8/3QK3 w - - 0 1", "d1d5", threshold)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(300, true)]
    [Arguments(301, false)]
    public async Task SeeGe_RookBehindCapturingRook_JoinsExchange(int threshold, bool expected)
    {
        await Assert.That(SeeGe("3r2k1/8/8/3n4/8/8/3R4/3R2K1 w - - 0 1", "d2d5", threshold)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(0, true)]
    [Arguments(100, true)]
    [Arguments(101, false)]
    public async Task SeeGe_RookBehindRecapturingRook_JoinsExchange(int threshold, bool expected)
    {
        await Assert.That(SeeGe("3r2k1/8/5n2/3p4/5N2/8/3R4/3R2K1 w - - 0 1", "f4d5", threshold)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(0, true)]
    [Arguments(1, false)]
    public async Task SeeGe_EnPassant_OpensFileBehindCapturedPawn(int threshold, bool expected)
    {
        await Assert.That(SeeGe("4k3/8/8/3pP3/8/8/7K/3r4 w - d6 0 1", "e5d6", threshold)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(-300, true)]
    [Arguments(-299, false)]
    public async Task SeeGe_QuietKnightMoveToPawnAttackedSquare_LosesKnight(int threshold, bool expected)
    {
        await Assert.That(SeeGe("4k3/8/8/8/4p3/8/8/4K1N1 w - - 0 1", "g1f3", threshold)).IsEqualTo(expected);
    }

    [Test]
    public async Task SeeGe_PromotionOntoDefendedSquare_Passes()
    {
        await Assert.That(SeeGe("3qk3/2P5/8/8/8/8/8/4K3 w - - 0 1", "c7c8q", 10_000)).IsTrue();
    }

    [Test]
    [Arguments(0, true)]
    [Arguments(100, true)]
    [Arguments(101, false)]
    public async Task SeeGe_KingRecaptureOntoSquareGuardedByKing_IsIllegal(int threshold, bool expected)
    {
        await Assert.That(SeeGe("8/5b2/4k3/3p4/2K5/8/3R4/8 w - - 0 1", "d2d5", threshold)).IsEqualTo(expected);
    }

    [Test]
    [Arguments(0, false)]
    [Arguments(-799, false)]
    [Arguments(-800, true)]
    public async Task SeeGe_KingRecapturesUndefendedQueen_LosesQueenForPawn(int threshold, bool expected)
    {
        await Assert.That(SeeGe("8/8/4k3/3p4/8/8/8/3QK3 w - - 0 1", "d1d5", threshold)).IsEqualTo(expected);
    }

    private static bool SeeGe(string fen, string uciMove, int threshold)
    {
        var game = new Game(Fen.Parse(fen));
        return StaticExchange.SeeGe(game.Position, TestMoves.Find(game, uciMove), threshold);
    }
}
