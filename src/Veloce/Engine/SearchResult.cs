using ChessLite.Movement;

namespace Veloce.Engine;

public sealed record SearchResult(
    int Depth,
    int SelectiveDepth,
    long Nodes,
    TimeSpan Elapsed,
    int HashFull,
    SearchLine[] Lines)
{
    public long TablebaseHits { get; init; }

    public Score Score => Lines[0].Score;

    public Move[] PrincipalVariation => Lines[0].PrincipalVariation;

    public Move? BestMove => PrincipalVariation.Length > 0 ? PrincipalVariation[0] : null;
}
