using ChessLite;
using ChessLite.Parsing;
using TUnit.Assertions.Enums;
using Veloce.Engine;
using Veloce.Uci;

namespace Veloce.UnitTests;

public class UciFormattingTests
{
    [Test]
    public async Task FormatMove_KnightPromotion_UsesUciKnightCharacter()
    {
        var move = PromotionMove("a7a8n");

        await Assert.That(UciFormatting.FormatMove(move, chess960: false)).IsEqualTo("a7a8n");
    }

    [Test]
    public async Task FormatMove_NullMove_ReturnsUciNullMove()
    {
        await Assert.That(UciFormatting.FormatMove(Move.NullMove, chess960: false)).IsEqualTo("0000");
    }

    [Test]
    public async Task FormatInfoLines_WithoutPrincipalVariation_OmitsPv()
    {
        var result = new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);

        await Assert.That(UciFormatting.FormatInfoLines(result, chess960: false).Single().ToString()).IsEqualTo("info depth 0 seldepth 0 multipv 1 score cp 0 nodes 0 nps 0 time 0 hashfull 0 tbhits 0");
    }

    [Test]
    public async Task FormatInfoLines_WithPrincipalVariation_FormatsAllMoves()
    {
        var game = new Game();
        var firstMove = TestMoves.Find(game, "e2e4");
        game.MakeMove(firstMove);
        var principalVariation = new[] { firstMove, TestMoves.Find(game, "e7e5") };
        var result = new SearchResult(2, 3, 100, TimeSpan.FromMilliseconds(10), 0, [new SearchLine(new Score(34), principalVariation)]);

        await Assert.That(UciFormatting.FormatInfoLines(result, chess960: false).Single().ToString()).IsEqualTo("info depth 2 seldepth 3 multipv 1 score cp 34 nodes 100 nps 10000 time 10 hashfull 0 tbhits 0 pv e2e4 e7e5");
    }

    [Test]
    public async Task FormatInfoLines_WithWinningMateScore_UsesMateNotation()
    {
        var result = new SearchResult(3, 0, 100, TimeSpan.Zero, 0, [new SearchLine(new Score(99_997), [TestMoves.Find(new Game(), "e2e4")])]);

        await Assert.That(UciFormatting.FormatInfoLines(result, chess960: false).Single().ToString()).Contains("score mate 2");
    }

    [Test]
    public async Task FormatInfoLines_WithLosingMateScore_UsesMateNotation()
    {
        var result = new SearchResult(3, 0, 100, TimeSpan.Zero, 0, [new SearchLine(new Score(-99_997), [TestMoves.Find(new Game(), "e2e4")])]);

        await Assert.That(UciFormatting.FormatInfoLines(result, chess960: false).Single().ToString()).Contains("score mate -2");
    }

    [Test]
    [Arguments(382, "cp 382")]
    [Arguments(99_995, "mate 3")]
    public async Task FormatInfoLines_WithLowerBoundScore_AppendsLowerBound(int value, string expectedScore)
    {
        var result = new SearchResult(4, 4, 100, TimeSpan.Zero, 0, [new SearchLine(new Score(value, ScoreBound.Lower), [])]);

        await Assert.That(UciFormatting.FormatInfoLines(result, chess960: false).Single().ToString()).IsEqualTo($"info depth 4 seldepth 4 multipv 1 score {expectedScore} lowerbound nodes 100 nps 100 time 0 hashfull 0 tbhits 0");
    }

    [Test]
    public async Task FormatInfoLines_WithTwoLines_NumbersEachLineAndSharesSearchStats()
    {
        var game = new Game();
        SearchLine[] lines =
        [
            new SearchLine(new Score(40), [TestMoves.Find(game, "e2e4")]),
            new SearchLine(new Score(25), [TestMoves.Find(game, "d2d4")]),
        ];
        var result = new SearchResult(5, 7, 2000, TimeSpan.FromMilliseconds(20), 3, lines);

        string[] expected =
        [
            "info depth 5 seldepth 7 multipv 1 score cp 40 nodes 2000 nps 100000 time 20 hashfull 3 tbhits 0 pv e2e4",
            "info depth 5 seldepth 7 multipv 2 score cp 25 nodes 2000 nps 100000 time 20 hashfull 3 tbhits 0 pv d2d4",
        ];
        await Assert.That(UciFormatting.FormatInfoLines(result, chess960: false).Select(line => line.ToString())).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task FormatReport_DepthCompleted_FormatsOneInfoLinePerLine()
    {
        var game = new Game();
        SearchLine[] lines =
        [
            new SearchLine(new Score(-12), [TestMoves.Find(game, "d2d4")]),
            new SearchLine(new Score(-30), [TestMoves.Find(game, "g1f3")]),
        ];
        var result = new SearchResult(5, 7, 2_000, TimeSpan.FromMilliseconds(4), 3, lines);

        string[] expected =
        [
            "info depth 5 seldepth 7 multipv 1 score cp -12 nodes 2000 nps 500000 time 4 hashfull 3 tbhits 0 pv d2d4",
            "info depth 5 seldepth 7 multipv 2 score cp -30 nodes 2000 nps 500000 time 4 hashfull 3 tbhits 0 pv g1f3",
        ];
        await Assert.That(UciFormatting.FormatReport(new SearchReport.DepthCompleted(result), chess960: false).Select(line => line.ToString())).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task FormatReport_CurrentMove_FormatsDepthMoveAndNumber()
    {
        var move = PromotionMove("a7a8q");

        await Assert.That(UciFormatting.FormatReport(new SearchReport.CurrentMove(12, move, 3), chess960: false).Single().ToString()).IsEqualTo("info depth 12 currmove a7a8q currmovenumber 3");
    }

    [Test]
    [Arguments(-57, "cp -57")]
    [Arguments(-99_996, "mate -2")]
    public async Task FormatReport_WindowFailedWithUpperBound_AppendsUpperBound(int value, string expectedScore)
    {
        var result = new SearchResult(6, 9, 100, TimeSpan.Zero, 0, [new SearchLine(new Score(value, ScoreBound.Upper), [])]);

        await Assert.That(UciFormatting.FormatReport(new SearchReport.WindowFailed(result), chess960: false).Single().ToString()).IsEqualTo($"info depth 6 seldepth 9 multipv 1 score {expectedScore} upperbound nodes 100 nps 100 time 0 hashfull 0 tbhits 0");
    }

    [Test]
    public async Task FormatInfoLines_WithTablebaseHits_ReportsTbhits()
    {
        var result = new SearchResult(2, 3, 100, TimeSpan.FromMilliseconds(10), 0, [new SearchLine(new Score(34), [])]) { TablebaseHits = 7 };

        await Assert.That(UciFormatting.FormatInfoLines(result, chess960: false).Single().ToString()).IsEqualTo("info depth 2 seldepth 3 multipv 1 score cp 34 nodes 100 nps 10000 time 10 hashfull 0 tbhits 7");
    }

    [Test]
    public async Task FormatReport_ProgressWithTablebaseHits_ReportsTbhits()
    {
        var progress = new SearchReport.Progress(10, TimeSpan.Zero, 0) { TablebaseHits = 3 };

        await Assert.That(UciFormatting.FormatReport(progress, chess960: false).Single().ToString()).IsEqualTo("info nodes 10 nps 10 time 0 hashfull 0 tbhits 3");
    }

    [Test]
    [Arguments(1_500_000L, 1_500, 42, "info nodes 1500000 nps 1000000 time 1500 hashfull 42 tbhits 0")]
    [Arguments(10L, 0, 0, "info nodes 10 nps 10 time 0 hashfull 0 tbhits 0")]
    public async Task FormatReport_Progress_FormatsNodesNpsTimeAndHashFull(long nodes, int milliseconds, int hashFull, string expected)
    {
        var progress = new SearchReport.Progress(nodes, TimeSpan.FromMilliseconds(milliseconds), hashFull);

        await Assert.That(UciFormatting.FormatReport(progress, chess960: false).Single().ToString()).IsEqualTo(expected);
    }

    [Test]
    public async Task FormatBestMove_WithPonderMove_AppendsPonder()
    {
        var game = new Game();
        var firstMove = TestMoves.Find(game, "e2e4");
        game.MakeMove(firstMove);
        var principalVariation = new[] { firstMove, TestMoves.Find(game, "e7e5") };
        var result = new SearchResult(2, 3, 100, TimeSpan.FromMilliseconds(10), 0, [new SearchLine(new Score(34), principalVariation)]);

        await Assert.That(UciFormatting.FormatBestMove(result, chess960: false).ToString()).IsEqualTo("bestmove e2e4 ponder e7e5");
    }

    [Test]
    public async Task FormatBestMove_WithSingleMovePrincipalVariation_OmitsPonder()
    {
        var bestMove = TestMoves.Find(new Game(), "e2e4");
        var result = new SearchResult(1, 1, 100, TimeSpan.Zero, 0, [new SearchLine(new Score(34), [bestMove])]);

        await Assert.That(UciFormatting.FormatBestMove(result, chess960: false).ToString()).IsEqualTo("bestmove e2e4");
    }

    [Test]
    public async Task FormatBestMove_WhenBestMoveIsMissing_ReturnsNullMove()
    {
        var result = new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);

        await Assert.That(UciFormatting.FormatBestMove(result, chess960: false).ToString()).IsEqualTo("bestmove 0000");
    }

    private static Move PromotionMove(string uci) =>
        Fen.Parse("7k/P7/8/8/8/8/8/K7 w - - 0 1").TryParseUciMove(uci, out var move)
            ? move
            : throw new InvalidOperationException($"Could not parse {uci}.");
}
