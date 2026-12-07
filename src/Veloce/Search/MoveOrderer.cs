using ChessLite.Movement;
using ChessLite.Primitives;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal enum QuietOrdering
{
    None,
    History,
    KillersAndHistory,
}

internal sealed class QuietHistory
{
    public const int MaxScore = 16_384;
    private const int MaxBonus = 1_200;

    private readonly int[] _scores = new int[2 * 64 * 64];

    public int this[Move move] => _scores[GetIndex(move)];

    public static int CutoffBonus(int depth) => Math.Min(16 * depth * depth + 32 * depth + 16, MaxBonus);

    public void Update(Move move, int bonus)
    {
        ref var score = ref _scores[GetIndex(move)];
        score += bonus - score * Math.Abs(bonus) / MaxScore;
    }

    public void Clear()
    {
        Array.Clear(_scores);
    }

    private static int GetIndex(Move move) => (GetSideIndex(move.PieceType) * 64 + (int)move.From) * 64 + (int)move.To;

    private static int GetSideIndex(PieceType pieceType)
    {
        return pieceType switch
        {
            PieceType.WhitePawn or PieceType.WhiteKnight or PieceType.WhiteBishop or PieceType.WhiteRook or PieceType.WhiteQueen or PieceType.WhiteKing => 0,
            _ => 1,
        };
    }
}

internal sealed class MoveOrderer(QuietHistory history)
{
    private const int TranspositionMoveScore = 1_000_000;
    private const int CaptureOrderingBaseScore = 100_000;
    private const int LosingCaptureOrderingBaseScore = -200_000;
    private const int CaptureOrderingVictimMultiplier = 16;
    private const int PrimaryKillerMoveScore = 90_000;
    private const int SecondaryKillerMoveScore = 80_000;
    private const int PawnOrderingValue = 100;
    private const int KnightOrderingValue = 320;
    private const int BishopOrderingValue = 330;
    private const int RookOrderingValue = 500;
    private const int QueenOrderingValue = 900;
    private const int KingOrderingValue = 20_000;

    private readonly CompactMove[] _primaryKillers = new CompactMove[Negamax.MaxSearchPly];
    private readonly CompactMove[] _secondaryKillers = new CompactMove[Negamax.MaxSearchPly];

    public Move PickNextRootMove(Span<Move> moves, Span<bool> losingCaptures, int moveCount, int startIndex, Move tableMove, Move diversifiedRootMove)
    {
        if (startIndex == 0 && diversifiedRootMove != Move.NullMove)
        {
            for (var i = 0; i < moveCount; i++)
            {
                if (moves[i] == diversifiedRootMove)
                {
                    Swap(moves, losingCaptures, startIndex, i);
                    return moves[startIndex];
                }
            }
        }

        return PickNextMove(moves, losingCaptures, moveCount, startIndex, tableMove, 0, QuietOrdering.History);
    }

    public Move PickNextMove(Span<Move> moves, Span<bool> losingCaptures, int moveCount, int startIndex, Move tableMove, int ply, QuietOrdering quietOrdering)
    {
        var bestIndex = startIndex;
        var bestScore = ScoreMove(moves[startIndex], losingCaptures[startIndex], tableMove, ply, quietOrdering);

        for (var i = startIndex + 1; i < moveCount; i++)
        {
            var score = ScoreMove(moves[i], losingCaptures[i], tableMove, ply, quietOrdering);
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }

        Swap(moves, losingCaptures, startIndex, bestIndex);
        return moves[startIndex];
    }

    private static void Swap(Span<Move> moves, Span<bool> losingCaptures, int first, int second)
    {
        (moves[first], moves[second]) = (moves[second], moves[first]);
        (losingCaptures[first], losingCaptures[second]) = (losingCaptures[second], losingCaptures[first]);
    }

    private int ScoreMove(Move move, bool losingCapture, Move tableMove, int ply, QuietOrdering quietOrdering)
    {
        if (move == tableMove)
        {
            return TranspositionMoveScore;
        }

        if (move.IsCapture)
        {
            var victimValue = GetPieceValue(move.CapturedPieceType);
            var attackerValue = GetPieceValue(move.PieceType);
            var baseScore = losingCapture ? LosingCaptureOrderingBaseScore : CaptureOrderingBaseScore;
            return baseScore + (victimValue * CaptureOrderingVictimMultiplier) - attackerValue;
        }

        if (quietOrdering == QuietOrdering.None || ply >= Negamax.MaxSearchPly)
        {
            return 0;
        }

        if (quietOrdering == QuietOrdering.KillersAndHistory)
        {
            var compactMove = new CompactMove(move);
            if (compactMove == _primaryKillers[ply])
            {
                return PrimaryKillerMoveScore;
            }

            if (compactMove == _secondaryKillers[ply])
            {
                return SecondaryKillerMoveScore;
            }
        }

        return history[move];
    }

    public bool IsKillerMove(int ply, Move move)
    {
        if (ply >= Negamax.MaxSearchPly)
        {
            return false;
        }

        var compactMove = new CompactMove(move);
        return compactMove == _primaryKillers[ply] || compactMove == _secondaryKillers[ply];
    }

    public void RecordQuietCutoff(int ply, Move move, int depth, ReadOnlySpan<Move> failedQuiets)
    {
        StoreKiller(ply, move);

        var bonus = QuietHistory.CutoffBonus(depth);
        history.Update(move, bonus);
        foreach (var failedQuiet in failedQuiets)
        {
            history.Update(failedQuiet, -bonus);
        }
    }

    private void StoreKiller(int ply, Move move)
    {
        if (ply >= Negamax.MaxSearchPly)
        {
            return;
        }

        var compactMove = new CompactMove(move);
        if (compactMove == _primaryKillers[ply])
        {
            return;
        }

        _secondaryKillers[ply] = _primaryKillers[ply];
        _primaryKillers[ply] = compactMove;
    }

    private static int GetPieceValue(PieceType pieceType)
    {
        return pieceType switch
        {
            PieceType.WhitePawn or PieceType.BlackPawn => PawnOrderingValue,
            PieceType.WhiteKnight or PieceType.BlackKnight => KnightOrderingValue,
            PieceType.WhiteBishop or PieceType.BlackBishop => BishopOrderingValue,
            PieceType.WhiteRook or PieceType.BlackRook => RookOrderingValue,
            PieceType.WhiteQueen or PieceType.BlackQueen => QueenOrderingValue,
            PieceType.WhiteKing or PieceType.BlackKing => KingOrderingValue,
            _ => 0,
        };
    }
}
