using ChessLite;
using Microsoft.Extensions.Time.Testing;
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

    private static SearchReporter CreateReporter(FakeTimeProvider clock, List<SearchReport> reports)
    {
        var transpositions = new TranspositionTable();
        var negamax = new Negamax(transpositions, new QuietHistory(), new PawnCorrectionHistory(), Network.Embedded, new Game(), long.MaxValue);
        return new SearchReporter(new SearchReporting(reports.Add) { Clock = clock }, transpositions, negamax);
    }
}
