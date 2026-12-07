using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using Veloce.Search;

namespace Veloce.UnitTests;

public class MoveOrdererTests
{
    [Test]
    public async Task PickNextMove_OrdersWinningCaptureFirstAndLosingCaptureAfterQuietsWithMinimumHistory()
    {
        var game = new Game(Fen.Parse("4k3/8/2p5/3p4/4P3/8/8/3QK3 w - - 0 1"));
        Span<Move> moves = stackalloc Move[218];
        var moveCount = game.WriteLegalMoves(moves);
        Span<bool> losingCaptures = stackalloc bool[moveCount];
        StaticExchange.MarkLosingCaptures(game.Position, moves[..moveCount], losingCaptures);
        var history = new QuietHistory();
        foreach (var move in moves[..moveCount])
        {
            if (!move.IsCapture)
            {
                history.Update(move, -QuietHistory.MaxScore);
            }
        }

        var ordering = new MoveOrderer(history);

        var order = new string[moveCount];
        for (var i = 0; i < moveCount; i++)
        {
            order[i] = ordering.PickNextMove(moves, losingCaptures, moveCount, i, Move.NullMove, ply: 0, QuietOrdering.KillersAndHistory).ToString();
        }

        await Assert.That(order[0]).IsEqualTo("e4d5");
        await Assert.That(order[^1]).IsEqualTo("d1d5");
    }
}
