using ChessLite;
using ChessLite.Movement;
using ChessLite.Primitives;

namespace Veloce.UnitTests;

internal static class TestMoves
{
    public static Move Find(Game game, string uciMove)
    {
        Span<Move> moves = stackalloc Move[218];
        var moveCount = game.WriteLegalMoves(moves);
        return Find(moves, moveCount, uciMove);
    }

    public static Move Find(ReadOnlySpan<Move> moves, int moveCount, string uciMove)
    {
        for (var i = 0; i < moveCount; i++)
        {
            if (moves[i].ToString() == uciMove) return moves[i];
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
