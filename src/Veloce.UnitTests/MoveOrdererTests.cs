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
        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        var moveCount = game.WriteLegalMoves(moves);
        Span<bool> losingCaptures = stackalloc bool[moveCount];
        StaticExchange.MarkLosingCaptures(game.Position, moves[..moveCount], losingCaptures);
        var quietMoves = moves[..moveCount].ToArray().Where(move => !move.IsCapture).ToArray();
        var previous = PieceTo.Of(quietMoves[0]);
        var beforePrevious = PieceTo.Of(quietMoves[1]);
        var history = new QuietHistory();
        foreach (var move in quietMoves)
        {
            history.Update(move, -QuietHistory.MaxScore, previous, beforePrevious);
        }

        var plies = PlyStack.Create();
        plies.SetMoveLeadingTo(1, beforePrevious);
        plies.SetMoveLeadingTo(2, previous);
        var ordering = new MoveOrderer(history, plies);

        var order = new string[moveCount];
        for (var i = 0; i < moveCount; i++)
        {
            order[i] = ordering.PickNextMove(moves, losingCaptures, moveCount, i, Move.NullMove, ply: 2, orderQuiets: true).ToString();
        }

        await Assert.That(order[0]).IsEqualTo("e4d5");
        await Assert.That(order[^1]).IsEqualTo("d1d5");
    }

    [Test]
    public async Task PickNextMove_PrefersTheQuietThatRefutedTheOpponentsPreviousMove()
    {
        var replies = LegalMoves("rnbqkbnr/pppp1ppp/8/4p3/4P3/8/PPPP1PPP/RNBQKBNR w KQkq - 0 2");
        var knightReply = replies.Single(move => move.ToString() == "g1f3");
        var bishopReply = replies.Single(move => move.ToString() == "f1c4");
        var openings = LegalMoves("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq - 0 1");
        var afterE5 = PieceTo.Of(openings.Single(move => move.ToString() == "e7e5"));
        var afterD5 = PieceTo.Of(openings.Single(move => move.ToString() == "d7d5"));
        var history = new QuietHistory();
        history.RecordCutoff(knightReply, [], depth: 6, afterE5, PieceTo.None);
        history.RecordCutoff(bishopReply, [], depth: 6, afterD5, PieceTo.None);

        await Assert.That(FirstQuietAfter(history, replies, afterE5)).IsEqualTo("g1f3");
        await Assert.That(FirstQuietAfter(history, replies, afterD5)).IsEqualTo("f1c4");
    }

    [Test]
    public async Task IndexOfFirstMax_ReturnsTheEarliestMaximumForEveryLength()
    {
        var random = new Random(7);
        for (var length = 1; length <= 64; length++)
        {
            for (var trial = 0; trial < 50; trial++)
            {
                var scores = Enumerable.Range(0, length).Select(_ => random.Next(-3, 3) * 100_000).ToArray();
                var expected = Array.IndexOf(scores, scores.Max());

                await Assert.That(MoveOrderer.IndexOfFirstMax(scores)).IsEqualTo(expected);
            }
        }
    }

    private static Move[] LegalMoves(string fen)
    {
        var game = new Game(Fen.Parse(fen));
        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        var moveCount = game.WriteLegalMoves(moves);
        return moves[..moveCount].ToArray();
    }

    private static string FirstQuietAfter(QuietHistory history, Move[] replies, PieceTo previous)
    {
        var moves = replies.ToArray();
        var losingCaptures = new bool[moves.Length];
        var plies = PlyStack.Create();
        plies.SetMoveLeadingTo(1, previous);
        var ordering = new MoveOrderer(history, plies);
        return ordering.PickNextMove(moves, losingCaptures, moves.Length, 0, Move.NullMove, ply: 1, orderQuiets: true).ToString();
    }
}
