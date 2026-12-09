using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using Microsoft.Extensions.Time.Testing;
using TUnit.Assertions.Enums;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Search;
using Veloce.Search.Transposition;

namespace Veloce.UnitTests;

public class SearchReporterTests
{
    [Test]
    public async Task ReportCurrentMove_ReportsOnlyOnceProgressDelayHasPassed()
    {
        var clock = new FakeTimeProvider();
        var reports = new List<SearchReport>();
        var move = TestMoves.Find(new Game(), "e2e4");
        using var reporter = CreateReporter(clock, reports);

        clock.Advance(TimeSpan.FromMilliseconds(999));
        reporter.ReportCurrentMove(3, move, 1);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        reporter.ReportCurrentMove(3, move, 2);

        await Assert.That(reports.OfType<SearchReport.CurrentMove>()).IsEquivalentTo([new SearchReport.CurrentMove(3, move, 2)]);
    }

    [Test]
    public async Task ReportDepthCompleted_BeforeProgressDelay_Reports()
    {
        var clock = new FakeTimeProvider();
        var reports = new List<SearchReport>();
        var move = TestMoves.Find(new Game(), "e2e4");
        using var reporter = CreateReporter(clock, reports);

        reporter.ReportDepthCompleted(1, [new SearchLine(new Score(20), [move])]);

        await Assert.That(reports.Count).IsEqualTo(1);
        await Assert.That(reports[0] is SearchReport.DepthCompleted { Result.Depth: 1 }).IsTrue();
    }

    [Test]
    public async Task ReportWindowFailures_BeforeProgressDelay_ReportNothing()
    {
        var clock = new FakeTimeProvider();
        var reports = new List<SearchReport>();
        var game = new Game();
        var move = TestMoves.Find(game, "e2e4");
        using var reporter = CreateReporter(clock, reports);

        clock.Advance(TimeSpan.FromMilliseconds(999));
        reporter.ReportFailLow(4, -30, [move]);
        reporter.ReportFailHigh(4, 30, move, game);

        await Assert.That(reports).IsEmpty();
    }

    [Test]
    public async Task ReportFailLow_ReportsUpperBoundWithThePreviousPrincipalVariationAsIs()
    {
        var clock = new FakeTimeProvider();
        var reports = new List<SearchReport>();
        var game = new Game();
        var firstMove = TestMoves.Find(game, "d2d4");
        game.MakeMove(firstMove);
        Move[] previousPrincipalVariation = [firstMove, TestMoves.Find(game, "d7d5")];
        using var reporter = CreateReporter(clock, reports);

        clock.Advance(TimeSpan.FromSeconds(1));
        reporter.ReportFailLow(6, -45, previousPrincipalVariation);

        var failed = reports.OfType<SearchReport.WindowFailed>().Single().Result;
        await Assert.That(failed.Depth).IsEqualTo(6);
        await Assert.That(failed.Score).IsEqualTo(new Score(-45, ScoreBound.Upper));
        await Assert.That(failed.PrincipalVariation).IsEquivalentTo(previousPrincipalVariation, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReportFailHigh_ReportsLowerBoundLedByCuttingMove()
    {
        var clock = new FakeTimeProvider();
        var reports = new List<SearchReport>();
        var game = new Game();
        var fen = Fen.Format(game);
        var cuttingMove = TestMoves.Find(game, "g1f3");
        using var reporter = CreateReporter(clock, reports);

        clock.Advance(TimeSpan.FromSeconds(1));
        reporter.ReportFailHigh(6, 45, cuttingMove, game);

        var failed = reports.OfType<SearchReport.WindowFailed>().Single().Result;
        await Assert.That(failed.Depth).IsEqualTo(6);
        await Assert.That(failed.Score).IsEqualTo(new Score(45, ScoreBound.Lower));
        await Assert.That(failed.PrincipalVariation[0]).IsEqualTo(cuttingMove);
        await Assert.That(Fen.Format(game)).IsEqualTo(fen);
    }

    [Test]
    public async Task Progress_ReportsAtProgressDelayThenOncePerSecond()
    {
        var clock = new FakeTimeProvider();
        var reports = new List<SearchReport>();
        using var reporter = CreateReporter(clock, reports);
        var progressCounts = new List<int>();

        foreach (var milliseconds in new[] { 999, 1, 500, 499, 1 })
        {
            clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
            progressCounts.Add(reports.OfType<SearchReport.Progress>().Count());
        }

        await Assert.That(string.Join(' ', progressCounts)).IsEqualTo("0 1 1 1 2");
        await Assert.That(string.Join(' ', reports.OfType<SearchReport.Progress>().Select(progress => progress.Elapsed.TotalMilliseconds))).IsEqualTo("1000 2000");
    }

    [Test]
    public async Task Dispose_StopsProgressReports()
    {
        var clock = new FakeTimeProvider();
        var reports = new List<SearchReport>();
        var reporter = CreateReporter(clock, reports);
        clock.Advance(TimeSpan.FromSeconds(1));

        reporter.Dispose();
        clock.Advance(TimeSpan.FromSeconds(5));

        await Assert.That(reports.Count).IsEqualTo(1);
    }

    [Test]
    public async Task FindBestMove_WhenAHelperSharesTheDeadline_ReportsDepthNodesOfEveryWorker()
    {
        var network = Network.Load(new MemoryStream(TestNetworks.MaterialFile()));
        using var deadline = new SearchDeadline(CancellationToken.None);
        var helper = IterativeDeepening.Helper(new TranspositionTable(), new QuietHistory(), new PawnCorrectionHistory(), network, helperNumber: 1)
            .FindBestMove(new Game(), new SearchLimits(Depth: 4), SearchTablebases.None, deadline);
        var completed = new List<SearchResult>();

        IterativeDeepening.Main(new TranspositionTable(), new QuietHistory(), new PawnCorrectionHistory(), network, TestReports.OnDepthCompleted(completed.Add))
            .FindBestMove(new Game(), new SearchLimits(Depth: 1), SearchTablebases.None, deadline);

        await Assert.That(completed[0].Nodes).IsGreaterThan(helper.Nodes);
    }

    private static SearchReporter CreateReporter(FakeTimeProvider clock, List<SearchReport> reports)
    {
        var transpositions = new TranspositionTable();
        var deadline = new SearchDeadline(CancellationToken.None);
        var negamax = new Negamax(transpositions, new QuietHistory(), new PawnCorrectionHistory(), Network.Embedded, new Game(), tablebases: null, deadline);
        return new SearchReporter(new SearchReporting(reports.Add) { Clock = clock }, transpositions, negamax, SearchTablebases.None, deadline);
    }
}
