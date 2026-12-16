using ChessLite;
using ChessLite.Movement;
using ChessLite.Primitives;

namespace Veloce.UnitTests;

internal static class TestMoves
{
    public static Move Find(Game game, string uciMove, bool chess960 = false)
    {
        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        var moveCount = game.WriteLegalMoves(moves);
        return Find(moves, moveCount, uciMove, chess960);
    }

    public static Move Find(ReadOnlySpan<Move> moves, int moveCount, string uciMove, bool chess960 = false)
    {
        for (var i = 0; i < moveCount; i++)
        {
            if (ChessLite.Parsing.Uci.Format(moves[i], chess960) == uciMove) return moves[i];
        }

        throw new InvalidOperationException($"Move not found: {uciMove}");
    }

    public static Move FindPromotion(ReadOnlySpan<Move> moves, int moveCount, PromotedPieceType promotedPieceType)
    {
        for (var i = 0; i < moveCount; i++)
        {
            if (moves[i].PromotedPieceType == promotedPieceType) return moves[i];
        }

        throw new InvalidOperationException($"Promotion move not found: {promotedPieceType}");
    }
}
