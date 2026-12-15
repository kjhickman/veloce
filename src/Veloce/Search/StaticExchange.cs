using ChessLite;
using ChessLite.Movement;
using ChessLite.Primitives;
using ChessLite.State;

namespace Veloce.Search;

internal static class StaticExchange
{
    private const int KingValue = 20_000;

    private static ReadOnlySpan<int> PieceValues => [0, 100, 300, 300, 500, 900, KingValue, 100, 300, 300, 500, 900, KingValue];

    public static int PieceValue(PieceType pieceType) => PieceValues[(int)pieceType];

    public static int WriteLosingCaptures(Position position, ReadOnlySpan<Move> moves, Span<Move> losingCaptures)
    {
        var count = 0;
        foreach (var move in moves)
        {
            if (move.IsCapture && !SeeGe(position, move, 0))
            {
                losingCaptures[count++] = move;
            }
        }

        return count;
    }

    public static bool SeeGe(Position position, Move move, int threshold)
    {
        if (move.PromotedPieceType != PromotedPieceType.None)
        {
            return true;
        }

        var swap = PieceValues[(int)move.CapturedPieceType] - threshold;
        if (swap < 0)
        {
            return false;
        }

        swap = PieceValues[(int)move.PieceType] - swap;
        if (swap <= 0)
        {
            return true;
        }

        var to = move.To;
        var occupied = position.AllPieces.ClearSquare(move.From).ClearSquare(move.CaptureSquare);

        var whiteToMove = position.SideToMove == PlayerColor.White;
        var result = 1;
        while (true)
        {
            whiteToMove = !whiteToMove;
            var sideAttackers = position.GetAttackersTo(to, occupied) & (whiteToMove ? position.WhitePieces : position.BlackPieces);
            if (sideAttackers.IsEmpty())
            {
                break;
            }

            result ^= 1;
            var attacker = whiteToMove ? PieceType.WhitePawn : PieceType.BlackPawn;
            var candidates = sideAttackers & position.GetPieceBitboard(attacker);
            while (candidates.IsEmpty())
            {
                attacker++;
                candidates = sideAttackers & position.GetPieceBitboard(attacker);
            }

            if (attacker is PieceType.WhiteKing or PieceType.BlackKing)
            {
                var opponentAttackers = position.GetAttackersTo(to, occupied) & (whiteToMove ? position.BlackPieces : position.WhitePieces);
                return (opponentAttackers.IsEmpty() ? result : result ^ 1) == 1;
            }

            swap = PieceValues[(int)attacker] - swap;
            if (swap < result)
            {
                break;
            }

            occupied = occupied.ClearSquare(candidates.GetFirstSquare());
        }

        return result == 1;
    }
}
