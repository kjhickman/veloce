namespace Veloce.Engine;

public sealed record SearchLimits(int? Depth = null, TimeSpan? MoveTime = null, long? Nodes = null);
