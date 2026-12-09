using ChessLite.Movement;

namespace Veloce.Engine;

public abstract record SearchReport
{
    private SearchReport() { }

    public sealed record DepthCompleted(SearchResult Result) : SearchReport;

    public sealed record CurrentMove(int Depth, Move Move, int Number) : SearchReport;

    public sealed record Progress(long Nodes, TimeSpan Elapsed, int HashFull) : SearchReport
    {
        public long TablebaseHits { get; init; }
    }

    public sealed record WindowFailed : SearchReport
    {
        internal WindowFailed(SearchResult result)
        {
            Result = result;
        }

        public SearchResult Result { get; }
    }
}
