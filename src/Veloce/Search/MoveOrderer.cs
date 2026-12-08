using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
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

internal readonly struct PieceTo
{
    public const int Count = 12 * 64;

    private PieceTo(int index)
    {
        Index = index;
    }

    public static PieceTo None => new(-1);

    public int Index { get; }

    public bool IsNone => Index < 0;

    public static PieceTo Of(Move move) => new(((int)move.PieceType - (int)PieceType.WhitePawn) * 64 + (int)move.To);
}

internal sealed class QuietHistory
{
    public const int MaxScore = 16_384;
    private const int MaxBonus = 1_200;

    private readonly int[] _butterfly = new int[2 * 64 * 64];
    private readonly int[] _continuation = new int[PieceTo.Count * PieceTo.Count];

    public int Score(Move move, PieceTo previous, PieceTo beforePrevious)
    {
        var pieceTo = PieceTo.Of(move);
        return _butterfly[GetButterflyIndex(move)]
            + GetContinuation(previous, pieceTo)
            + GetContinuation(beforePrevious, pieceTo);
    }

    public void RecordCutoff(Move move, ReadOnlySpan<Move> failedQuiets, int depth, PieceTo previous, PieceTo beforePrevious)
    {
        var bonus = CutoffBonus(depth);
        Update(move, bonus, previous, beforePrevious);
        foreach (var failedQuiet in failedQuiets)
        {
            Update(failedQuiet, -bonus, previous, beforePrevious);
        }
    }

    public void Update(Move move, int bonus, PieceTo previous, PieceTo beforePrevious)
    {
        var pieceTo = PieceTo.Of(move);
        ApplyGravity(ref _butterfly[GetButterflyIndex(move)], bonus);
        UpdateContinuation(previous, pieceTo, bonus);
        UpdateContinuation(beforePrevious, pieceTo, bonus);
    }

    public void Clear()
    {
        Array.Clear(_butterfly);
        Array.Clear(_continuation);
    }

    private static int CutoffBonus(int depth) => Math.Min(16 * depth * depth + 32 * depth + 16, MaxBonus);

    private int GetContinuation(PieceTo previous, PieceTo pieceTo) =>
        previous.IsNone ? 0 : _continuation[GetContinuationIndex(previous, pieceTo)];

    private void UpdateContinuation(PieceTo previous, PieceTo pieceTo, int bonus)
    {
        if (!previous.IsNone)
        {
            ApplyGravity(ref _continuation[GetContinuationIndex(previous, pieceTo)], bonus);
        }
    }

    private static int GetContinuationIndex(PieceTo previous, PieceTo pieceTo) => previous.Index * PieceTo.Count + pieceTo.Index;

    private static void ApplyGravity(ref int score, int bonus)
    {
        score += bonus - score * Math.Abs(bonus) / MaxScore;
    }

    private static int GetButterflyIndex(Move move) => (GetSideIndex(move.PieceType) * 64 + (int)move.From) * 64 + (int)move.To;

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
    private readonly PieceTo[] _movesLeadingTo = CreateMoveStack();

    public void SetMoveLeadingTo(int ply, PieceTo move)
    {
        if (ply < Negamax.MaxSearchPly)
        {
            _movesLeadingTo[ply] = move;
        }
    }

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

    public void ScoreMoves(ReadOnlySpan<Move> moves, ReadOnlySpan<bool> losingCaptures, Span<int> scores, Move tableMove, int ply, QuietOrdering quietOrdering)
    {
        for (var i = 0; i < scores.Length; i++)
        {
            scores[i] = ScoreMove(moves[i], losingCaptures[i], tableMove, ply, quietOrdering);
        }
    }

    public static Move PickNextScoredMove(Span<Move> moves, Span<bool> losingCaptures, Span<int> scores, int startIndex)
    {
        var bestIndex = startIndex + IndexOfFirstMax(scores[startIndex..]);
        Swap(moves, losingCaptures, startIndex, bestIndex);
        (scores[startIndex], scores[bestIndex]) = (scores[bestIndex], scores[startIndex]);
        return moves[startIndex];
    }

    internal static int IndexOfFirstMax(ReadOnlySpan<int> scores)
    {
        if (!Vector128.IsHardwareAccelerated || scores.Length < Vector128<int>.Count)
        {
            var bestIndex = 0;
            var bestScore = scores[0];
            for (var i = 1; i < scores.Length; i++)
            {
                var score = scores[i];
                bestIndex = score > bestScore ? i : bestIndex;
                bestScore = Math.Max(score, bestScore);
            }

            return bestIndex;
        }

        ref var first = ref MemoryMarshal.GetReference(scores);
        var lastOffset = (nuint)(scores.Length - Vector128<int>.Count);
        var max = Vector128.LoadUnsafe(ref first, lastOffset);
        for (nuint offset = 0; offset < lastOffset; offset += (nuint)Vector128<int>.Count)
        {
            max = Vector128.Max(max, Vector128.LoadUnsafe(ref first, offset));
        }

        var best = Math.Max(Math.Max(max[0], max[1]), Math.Max(max[2], max[3]));
        return scores.IndexOf(best);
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

        return QuietHistoryScore(ply, move);
    }

    public int QuietHistoryScore(int ply, Move move)
    {
        var (previous, beforePrevious) = GetPreviousMoves(ply);
        return history.Score(move, previous, beforePrevious);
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

        var (previous, beforePrevious) = GetPreviousMoves(ply);
        history.RecordCutoff(move, failedQuiets, depth, previous, beforePrevious);
    }

    private (PieceTo Previous, PieceTo BeforePrevious) GetPreviousMoves(int ply) =>
        ply is > 0 and < Negamax.MaxSearchPly
            ? (_movesLeadingTo[ply], _movesLeadingTo[ply - 1])
            : (PieceTo.None, PieceTo.None);

    private static PieceTo[] CreateMoveStack()
    {
        var moves = new PieceTo[Negamax.MaxSearchPly];
        Array.Fill(moves, PieceTo.None);
        return moves;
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
