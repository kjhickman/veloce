using ChessLite.Movement;

namespace Veloce.Search;

internal readonly record struct SearchNode(int Ply, int Depth, bool IsPvNode, bool InCheck, bool Improving, Move TableMove);
