using ChessLite.Primitives;
using ChessLite.State;
using Veloce.Engine;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class PawnCorrectionHistory
{
    private const int Size = 16_384;
    private const int Grain = 256;
    private const int MaxWeight = 16;
    private const int MaxCorrection = Grain * 32;

    private readonly int[] _corrections = new int[2 * Size];

    public int Correct(Position position, int rawEval)
    {
        var corrected = rawEval + _corrections[GetIndex(position)] / Grain;
        return Math.Clamp(corrected, -Score.MaxStaticEvaluation, Score.MaxStaticEvaluation);
    }

    public void Update(Position position, int depth, int rawEval, int bestScore, TranspositionBound bound)
    {
        if (Math.Abs(bestScore) >= Score.DecisiveThreshold
            || (bound == TranspositionBound.Lower && bestScore <= rawEval)
            || (bound == TranspositionBound.Upper && bestScore >= rawEval))
        {
            return;
        }

        ref var correction = ref _corrections[GetIndex(position)];
        var diff = (bestScore - rawEval) * Grain;
        var weight = Math.Min(depth + 1, MaxWeight);
        correction = Math.Clamp((correction * (Grain - weight) + diff * weight) / Grain, -MaxCorrection, MaxCorrection);
    }

    public void Clear()
    {
        Array.Clear(_corrections);
    }

    private static int GetIndex(Position position)
    {
        ulong whitePawns = position.GetPieceBitboard(PieceType.WhitePawn);
        ulong blackPawns = position.GetPieceBitboard(PieceType.BlackPawn);
        var key = whitePawns * 0x9E3779B97F4A7C15UL ^ blackPawns * 0xC2B2AE3D27D4EB4FUL;
        key ^= key >> 32;
        return (position.WhiteToMove ? 0 : Size) + (int)(key & (Size - 1));
    }
}
