using Veloce.Engine;

namespace Veloce.Search;

internal sealed partial class Negamax
{
    internal const int MaxSearchPly = 128;
    private const int MaxQuiescencePly = 8;

    private const int InitialAspirationWindow = 25;
    private const int MaxAspirationWindow = Score.Mate * 2;

    private const int NullMoveMinDepth = 3;
    private const int NullMoveReduction = 2;

    private const int LateMoveReductionMinDepth = 3;
    private const int LateMoveReductionMinSearchedMoves = 4;
    private const int LateMoveReduction = 1;

    private const ulong HalfmoveHashMultiplier = 0x9E37_79B9_7F4A_7C15UL;
}
