using ChessLite.Movement;
using ChessLite.Primitives;

namespace Veloce.Search;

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

    private static int CutoffBonus(int depth) => Math.Min(
        SearchParameters.Current.HistoryBonusDepthSquared * depth * depth
        + SearchParameters.Current.HistoryBonusDepth * depth
        + SearchParameters.Current.HistoryBonusBase,
        SearchParameters.Current.HistoryMaxBonus);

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

    private static int GetSideIndex(PieceType pieceType) => pieceType.IsWhite() ? 0 : 1;
}

internal sealed class MoveOrderer(QuietHistory history, PlyStack plies)
{
    internal const int CaptureOrderingBaseScore = 100_000;
    internal const int LosingCaptureOrderingBaseScore = -200_000;
    private const int TranspositionMoveScore = 1_000_000;
    private const int CaptureOrderingVictimMultiplier = 16;

    public Move PickNextRootMove(Span<Move> moves, int startIndex, ReadOnlySpan<Move> losingCaptures, Move tableMove, Move diversifiedRootMove)
    {
        var diversifiedIndex = startIndex == 0 && diversifiedRootMove != Move.NullMove ? moves.IndexOf(diversifiedRootMove) : -1;
        var bestIndex = diversifiedIndex >= 0 ? diversifiedIndex : IndexOfBestRootMove(moves, startIndex, losingCaptures, tableMove);
        (moves[startIndex], moves[bestIndex]) = (moves[bestIndex], moves[startIndex]);
        return moves[startIndex];
    }

    internal static int CaptureScore(Move capture) =>
        StaticExchange.PieceValue(capture.CapturedPieceType) * CaptureOrderingVictimMultiplier - StaticExchange.PieceValue(capture.PieceType);

    private int IndexOfBestRootMove(ReadOnlySpan<Move> moves, int startIndex, ReadOnlySpan<Move> losingCaptures, Move tableMove)
    {
        var bestIndex = startIndex;
        var bestScore = int.MinValue;
        for (var i = startIndex; i < moves.Length; i++)
        {
            var move = moves[i];
            var score = ScoreRootMove(move, move.IsCapture && losingCaptures.Contains(move), tableMove);
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private int ScoreRootMove(Move move, bool losingCapture, Move tableMove)
    {
        if (move == tableMove)
        {
            return TranspositionMoveScore;
        }

        if (move.IsCapture)
        {
            return (losingCapture ? LosingCaptureOrderingBaseScore : CaptureOrderingBaseScore) + CaptureScore(move);
        }

        return QuietHistoryScore(0, move);
    }

    public int QuietHistoryScore(int ply, Move move)
    {
        var (previous, beforePrevious) = plies.PreviousMoves(ply);
        return history.Score(move, previous, beforePrevious);
    }

    public void RecordQuietCutoff(int ply, Move move, int depth, ReadOnlySpan<Move> failedQuiets)
    {
        plies.StoreKiller(ply, move);

        var (previous, beforePrevious) = plies.PreviousMoves(ply);
        history.RecordCutoff(move, failedQuiets, depth, previous, beforePrevious);
    }
}
