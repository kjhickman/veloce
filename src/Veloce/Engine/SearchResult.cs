using ChessLite.Movement;

namespace Veloce.Engine;

public sealed record SearchResult(
    int Depth,
    int SelectiveDepth,
    Score Score,
    long Nodes,
    TimeSpan Elapsed,
    int HashFull,
    Move[] PrincipalVariation)
{
    public Move? BestMove => PrincipalVariation.Length > 0 ? PrincipalVariation[0] : null;
}
