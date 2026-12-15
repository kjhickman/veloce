using Veloce.Engine;

namespace Veloce.UnitTests;

internal static class SeedPositions
{
    public const string CastlesEnPassantAndPromotions = "r3k2r/1P4P1/8/3pP3/8/8/6p1/R3K2R w KQkq d6 0 1";
    public const string WinningAndLosingCapture = "4k3/8/2p5/3p4/4P3/8/8/3QK3 w - - 0 1";
    public const string CheckWithEveryEvasionKind = "4k3/8/3p4/2b5/8/1N6/6PP/2Q2RK1 w - - 0 1";
    public const string MostLegalMoves = "R6R/3Q4/1Q4Q1/4Q3/2Q4Q/Q4Q2/pp1Q4/kBNN1KB1 w - - 0 1";
    public const string Checkmate = "R5k1/5ppp/8/8/8/8/8/6K1 b - - 0 1";
    public const string Stalemate = "7k/5Q2/6K1/8/8/8/8/8 b - - 0 1";

    private static readonly string[] MoveKinds =
    [
        CastlesEnPassantAndPromotions,
        "r3k2r/1P4P1/8/3pP3/8/8/6p1/R3K2R b KQkq - 0 1",
        "r1bqkb1r/pppp1ppp/2n2n2/4p3/2B1P3/5N2/PPPP1PPP/RNBQK2R w KQkq - 4 4",
        WinningAndLosingCapture,
        CheckWithEveryEvasionKind,
        MostLegalMoves,
        "4k3/8/8/8/8/8/4q3/4K3 w - - 0 1",
        Checkmate,
        Stalemate,
    ];

    public static readonly string[] Fens = [.. MoveKinds, .. MoveKinds.Select(MirroredFen.Of), .. BenchPositions.Fens];
}
