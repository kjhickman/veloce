using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.Primitives;
using TUnit.Assertions.Enums;
using Veloce.Search.Transposition;

namespace Veloce.UnitTests;

public class CompactMoveTests
{
    [Test]
    public async Task FindMatchingMove_WhenNullMove_ReturnsNullMove()
    {
        var compactMove = new CompactMove(Move.NullMove);

        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        var matchedMove = compactMove.FindMatchingMove(moves, 0);

        await Assert.That(matchedMove).IsEqualTo(Move.NullMove);
    }

    [Test]
    public async Task FindMatchingMove_WhenMoveExists_ReturnsMatchingMove()
    {
        var game = new Game();
        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        var moveCount = game.WriteLegalMoves(moves);
        var expectedMove = TestMoves.Find(moves, moveCount, "e2e4");
        var compactMove = new CompactMove(expectedMove);

        var matchedMove = compactMove.FindMatchingMove(moves, moveCount);

        await Assert.That(matchedMove).IsEqualTo(expectedMove);
    }

    [Test]
    public async Task FindMatchingMove_WhenPromotionExists_MatchesPromotionType()
    {
        var game = new Game(Fen.Parse("4k3/P7/8/8/8/8/8/4K3 w - - 0 1"));
        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        var moveCount = game.WriteLegalMoves(moves);
        var expectedMove = TestMoves.FindPromotion(moves, moveCount, PromotedPieceType.Queen);
        var compactMove = new CompactMove(expectedMove);

        var matchedMove = compactMove.FindMatchingMove(moves, moveCount);

        await Assert.That(matchedMove).IsEqualTo(expectedMove);
    }

    [Test]
    public async Task FindLegalMove_RoundTripsEveryLegalMove()
    {
        foreach (var fen in SeedPositions.Fens)
        {
            var game = new Game(Fen.Parse(fen));
            var legalMoves = game.GetLegalMoves();

            var found = legalMoves.Select(move => new CompactMove(move).FindLegalMove(game));

            await Assert.That(found).IsEquivalentTo(legalMoves, CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task FindLegalMove_WhenEmpty_ReturnsNullMove()
    {
        var compactMove = new CompactMove(Move.NullMove);

        await Assert.That(compactMove.FindLegalMove(new Game())).IsEqualTo(Move.NullMove);
    }

    [Test]
    [Arguments("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR w KQkq - 0 1", "e4e5", "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1")]
    [Arguments("4k3/8/8/8/8/8/4N3/4K3 w - - 0 1", "e2c3", "4k3/8/8/8/8/4r3/4N3/4K3 w - - 0 1")]
    [Arguments("r3k3/8/8/8/8/8/8/R3K2R w KQq - 0 1", "e1g1", "r3k3/8/8/8/8/5r2/8/R3K2R w KQq - 0 1")]
    public async Task FindLegalMove_WhenTheMoveIsNotLegalHere_ReturnsNullMove(string legalIn, string uciMove, string notLegalIn)
    {
        var compactMove = new CompactMove(TestMoves.Find(new Game(Fen.Parse(legalIn)), uciMove));

        await Assert.That(compactMove.FindLegalMove(new Game(Fen.Parse(notLegalIn)))).IsEqualTo(Move.NullMove);
    }
}
