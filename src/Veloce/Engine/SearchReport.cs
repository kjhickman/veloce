namespace Veloce.Engine;

public abstract record SearchReport
{
    private SearchReport() { }

    public sealed record DepthCompleted(SearchResult Result) : SearchReport;
}
