namespace Veloce.Engine;

public sealed record BenchResult(long Nodes, TimeSpan Elapsed)
{
    public long Nps => Elapsed.Ticks > 0 ? Nodes * TimeSpan.TicksPerSecond / Elapsed.Ticks : Nodes;
}
