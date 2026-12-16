using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.State;

namespace Veloce.Benchmarks;

internal readonly record struct MoveStep(MoveDelta Delta, Position After);

internal static class MoveSequence
{
    public const int StepCount = 16;

    private const string RootFen = "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";

    private static readonly string[] UciMoves =
    [
        "e1g1",
        "e8g8",
        "a2a3",
        "b4a3",
        "b2a3",
        "d7d6",
        "e5d3",
        "b6c4",
        "g1h1",
        "c4a3",
        "a1a3",
        "a6d3",
        "e2d3",
        "e6e5",
        "h1g1",
        "f6d7",
    ];

    public static (Position Root, MoveStep[] Steps) Build()
    {
        var root = Fen.Parse(RootFen);
        var game = new Game(root);
        var steps = new MoveStep[UciMoves.Length];
        for (var i = 0; i < UciMoves.Length; i++)
        {
            if (!game.TryParseUciMove(UciMoves[i], out var move))
            {
                throw new InvalidOperationException($"Could not parse sequence move {UciMoves[i]} at ply {i}.");
            }

            game.MakeMoveUnchecked(move);
            steps[i] = new MoveStep(MoveDelta.From(move), game.Position);
        }

        return (root, steps);
    }
}
