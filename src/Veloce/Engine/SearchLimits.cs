using ChessLite.Movement;

namespace Veloce.Engine;

public sealed record SearchLimits(int? Depth = null, TimeBudget? Time = null, long? Nodes = null, IReadOnlyList<Move>? SearchMoves = null, int? Mate = null, int MultiPv = 1);
