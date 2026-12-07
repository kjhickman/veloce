using ChessLite.Primitives;
using Veloce.Evaluation.Nnue;

namespace Veloce.UnitTests;

public class FeatureTableTests
{
    [Test]
    [Arguments(PieceType.WhitePawn, Square.e2, 12, 436)]
    [Arguments(PieceType.WhiteKnight, Square.g1, 70, 510)]
    [Arguments(PieceType.BlackQueen, Square.d8, 699, 259)]
    [Arguments(PieceType.BlackKing, Square.e8, 764, 324)]
    public async Task Features_ForPieceOnSquare_MatchBulletChess768(PieceType pieceType, Square square, int whiteFeature, int blackFeature)
    {
        var index = FeatureTable.Index(pieceType, square);

        await Assert.That(FeatureTable.White[index]).IsEqualTo(whiteFeature);
        await Assert.That(FeatureTable.Black[index]).IsEqualTo(blackFeature);
    }
}
