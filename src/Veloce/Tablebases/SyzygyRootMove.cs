using ChessLite.Movement;

namespace Veloce.Tablebases;

public readonly record struct SyzygyRootMove(Move Move, SyzygyWdl Wdl, int? Dtz, int Rank);

public enum SyzygyRootTables
{
    None,
    Wdl,
    Dtz,
}
