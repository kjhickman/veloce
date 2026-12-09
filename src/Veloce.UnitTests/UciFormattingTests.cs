using ChessLite;
using ChessLite.Movement;
using ChessLite.Primitives;
using Veloce.Engine;
using Veloce.Uci;

namespace Veloce.UnitTests;

public class UciFormattingTests
{
    [Test]
    public async Task FormatMove_KnightPromotion_UsesUciKnightCharacter()
    {
        var move = Move.CreatePromotion(Square.a7, Square.a8, PieceType.WhitePawn, PromotedPieceType.Knight);

        await Assert.That(UciFormatting.FormatMove(move)).IsEqualTo("a7a8n");
    }

    [Test]
    public async Task FormatMove_NullMove_ReturnsUciNullMove()
    {
        await Assert.That(UciFormatting.FormatMove(Move.NullMove)).IsEqualTo("0000");
    }

    [Test]
    public async Task FormatInfo_WithoutPrincipalVariation_OmitsPv()
    {
        var result = new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);

        await Assert.That(UciFormatting.FormatInfo(result)).IsEqualTo("info depth 0 seldepth 0 multipv 1 score cp 0 nodes 0 nps 0 time 0 hashfull 0");
    }

    [Test]
    public async Task FormatInfo_WithPrincipalVariation_FormatsAllMoves()
    {
        var game = new Game();
        var firstMove = TestMoves.Find(game, "e2e4");
        game.MakeMove(firstMove);
        var principalVariation = new[] { firstMove, TestMoves.Find(game, "e7e5") };
        var result = new SearchResult(2, 3, 100, TimeSpan.FromMilliseconds(10), 0, [new SearchLine(new Score(34), principalVariation)]);

        await Assert.That(UciFormatting.FormatInfo(result)).IsEqualTo("info depth 2 seldepth 3 multipv 1 score cp 34 nodes 100 nps 10000 time 10 hashfull 0 pv e2e4 e7e5");
    }

    [Test]
    public async Task FormatInfo_WithWinningMateScore_UsesMateNotation()
    {
        var result = new SearchResult(3, 0, 100, TimeSpan.Zero, 0, [new SearchLine(new Score(99_997), [TestMoves.Find(new Game(), "e2e4")])]);

        await Assert.That(UciFormatting.FormatInfo(result)).Contains("score mate 2");
    }

    [Test]
    public async Task FormatInfo_WithLosingMateScore_UsesMateNotation()
    {
        var result = new SearchResult(3, 0, 100, TimeSpan.Zero, 0, [new SearchLine(new Score(-99_997), [TestMoves.Find(new Game(), "e2e4")])]);

        await Assert.That(UciFormatting.FormatInfo(result)).Contains("score mate -2");
    }

    [Test]
    [Arguments(382, "cp 382")]
    [Arguments(99_995, "mate 3")]
    public async Task FormatInfo_WithLowerBoundScore_AppendsLowerBound(int value, string expectedScore)
    {
        var result = new SearchResult(4, 4, 100, TimeSpan.Zero, 0, [new SearchLine(new Score(value, ScoreBound.Lower), [])]);

        await Assert.That(UciFormatting.FormatInfo(result)).IsEqualTo($"info depth 4 seldepth 4 multipv 1 score {expectedScore} lowerbound nodes 100 nps 100 time 0 hashfull 0");
    }

    [Test]
    public async Task FormatBestMove_WithPonderMove_AppendsPonder()
    {
        var game = new Game();
        var firstMove = TestMoves.Find(game, "e2e4");
        game.MakeMove(firstMove);
        var principalVariation = new[] { firstMove, TestMoves.Find(game, "e7e5") };
        var result = new SearchResult(2, 3, 100, TimeSpan.FromMilliseconds(10), 0, [new SearchLine(new Score(34), principalVariation)]);

        await Assert.That(UciFormatting.FormatBestMove(result)).IsEqualTo("bestmove e2e4 ponder e7e5");
    }

    [Test]
    public async Task FormatBestMove_WithSingleMovePrincipalVariation_OmitsPonder()
    {
        var bestMove = TestMoves.Find(new Game(), "e2e4");
        var result = new SearchResult(1, 1, 100, TimeSpan.Zero, 0, [new SearchLine(new Score(34), [bestMove])]);

        await Assert.That(UciFormatting.FormatBestMove(result)).IsEqualTo("bestmove e2e4");
    }

    [Test]
    public async Task FormatBestMove_WhenBestMoveIsMissing_ReturnsNullMove()
    {
        var result = new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);

        await Assert.That(UciFormatting.FormatBestMove(result)).IsEqualTo("bestmove 0000");
    }

}
