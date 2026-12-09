using ChessLite.Movement;

namespace Veloce.Engine;

public abstract record SearchReport
{
    private SearchReport() { }

    public sealed record DepthCompleted(SearchResult Result) : SearchReport;

    public sealed record CurrentMove(int Depth, Move Move, int Number) : SearchReport;
}
