namespace Veloce.Engine;

public sealed record SearchLimits(int? Depth = null, TimeBudget? Time = null, long? Nodes = null);
