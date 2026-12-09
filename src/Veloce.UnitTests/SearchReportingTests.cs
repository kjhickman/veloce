using ChessLite.Parsing;
using Microsoft.Extensions.Time.Testing;
using TUnit.Assertions.Enums;
using Veloce.Engine;

namespace Veloce.UnitTests;

public class SearchReportingTests
{
    public const string FailLowFen = "5k2/7R/4P2p/5K2/p1r2P1p/8/8/8 b - - 0 1";
    public const string FailHighFen = "7k/3r1r2/8/8/4N3/8/8/R3R2K w - - 0 1";

    [Test]
    [Arguments(FailLowFen, 1)]
    [Arguments(FailHighFen, 1)]
    [Arguments(FailLowFen, 3)]
    [Arguments(FailHighFen, 3)]
    public async Task FindBestMove_WithZeroProgressDelay_SearchesTheSameAsWithoutReporting(string fen, int multiPv)
    {
        var limits = new SearchLimits(Depth: 8, MultiPv: multiPv);
        var reports = new List<SearchReport>();
        var silent = Engine(fen).FindBestMove(limits);

        var reported = Engine(fen).FindBestMove(limits, new SearchReporting(reports.Add) { ProgressDelay = TimeSpan.Zero });

        await Assert.That(reports.OfType<SearchReport.CurrentMove>()).IsNotEmpty();
        await Assert.That(reports.OfType<SearchReport.WindowFailed>()).IsNotEmpty();
        await Assert.That(reported.Lines.Length).IsEqualTo(multiPv);
        await Assert.That(reported.Nodes).IsEqualTo(silent.Nodes);
        await Assert.That(Describe(reported.Lines)).IsEqualTo(Describe(silent.Lines));
    }

    [Test]
    public async Task FindBestMove_WithMultiPvAndZeroProgressDelay_StartsEachLinesMoveNumbersAtItsRank()
    {
        const int legalMoves = 20;
        var reports = new List<SearchReport>();

        TestNetworks.MaterialEngine().FindBestMove(new SearchLimits(Depth: 6, MultiPv: 3), new SearchReporting(reports.Add) { ProgressDelay = TimeSpan.Zero });

        var numbers = new List<int>();
        foreach (var report in reports)
        {
            if (report is SearchReport.CurrentMove currentMove)
            {
                numbers.Add(currentMove.Number);
            }
            else if (report is SearchReport.DepthCompleted)
            {
                var runs = ConsecutiveRuns(numbers);
                var starts = runs.Select(run => run.Start).ToArray();
                await Assert.That(starts).IsEquivalentTo(starts.Order(), CollectionOrdering.Matching);
                await Assert.That(runs.GroupBy(run => run.Start).Select(line => line.Last())).IsEquivalentTo([(1, legalMoves), (2, legalMoves), (3, legalMoves)], CollectionOrdering.Matching);
                numbers.Clear();
            }
        }

        await Assert.That(reports.OfType<SearchReport.DepthCompleted>().Count()).IsEqualTo(6);
    }

    [Test]
    [Arguments(FailLowFen, ScoreBound.Upper)]
    [Arguments(FailHighFen, ScoreBound.Lower)]
    public async Task FindBestMove_WhenRootScoreLeavesTheWindow_ReportsTheBoundBeforeCompletingThatDepth(string fen, ScoreBound expectedBound)
    {
        var reports = new List<SearchReport>();

        Engine(fen).FindBestMove(new SearchLimits(Depth: 8), new SearchReporting(reports.Add) { ProgressDelay = TimeSpan.Zero });

        var failedIndex = reports.FindIndex(report => report is SearchReport.WindowFailed failed && failed.Result.Score.Bound == expectedBound);
        await Assert.That(failedIndex).IsGreaterThan(0);
        var failed = ((SearchReport.WindowFailed)reports[failedIndex]).Result;
        var previous = reports.Take(failedIndex).OfType<SearchReport.DepthCompleted>().Last().Result;
        var next = reports.Skip(failedIndex).OfType<SearchReport.DepthCompleted>().First().Result;
        await Assert.That(previous.Depth).IsEqualTo(failed.Depth - 1);
        await Assert.That(next.Depth).IsEqualTo(failed.Depth);
        await Assert.That(expectedBound == ScoreBound.Upper ? failed.Score.Value < previous.Score.Value : failed.Score.Value > previous.Score.Value).IsTrue();
        await Assert.That(failed.PrincipalVariation).IsNotEmpty();
        await Assert.That(reports.OfType<SearchReport.DepthCompleted>().All(completed => completed.Result.Score.Bound == ScoreBound.Exact)).IsTrue();
    }

    [Test]
    [Arguments(FailLowFen)]
    [Arguments(FailHighFen)]
    public async Task FindBestMove_WithMultiPvAndZeroProgressDelay_ReportsFailedWindowsOnlyForTheFirstLine(string fen)
    {
        var reports = new List<SearchReport>();

        Engine(fen).FindBestMove(new SearchLimits(Depth: 8, MultiPv: 3), new SearchReporting(reports.Add) { ProgressDelay = TimeSpan.Zero });

        var runStart = 0;
        var previousNumber = 0;
        var failedRunStarts = new List<int>();
        foreach (var report in reports)
        {
            if (report is SearchReport.CurrentMove currentMove)
            {
                runStart = currentMove.Number == previousNumber + 1 ? runStart : currentMove.Number;
                previousNumber = currentMove.Number;
            }
            else if (report is SearchReport.WindowFailed)
            {
                failedRunStarts.Add(runStart);
            }
        }

        await Assert.That(failedRunStarts).IsNotEmpty();
        await Assert.That(failedRunStarts.All(start => start == 1)).IsTrue();
    }

    [Test]
    public async Task FindBestMove_OnFourThreadsWithZeroProgressDelay_ReportsOneWorkersRootMovesInSearchOrder()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetThreadCount(4);
        var currentMoves = new List<SearchReport.CurrentMove>();

        engine.FindBestMove(new SearchLimits(Depth: 7), new SearchReporting(report =>
        {
            if (report is SearchReport.CurrentMove currentMove)
            {
                currentMoves.Add(currentMove);
            }
        }) { ProgressDelay = TimeSpan.Zero });

        await Assert.That(currentMoves.Count).IsGreaterThan(20);
        await Assert.That(currentMoves[0].Number).IsEqualTo(1);
        foreach (var (previous, next) in currentMoves.Zip(currentMoves.Skip(1)))
        {
            await Assert.That(next.Number == 1 || next.Number == previous.Number + 1).IsTrue();
            await Assert.That(next.Depth).IsGreaterThanOrEqualTo(previous.Depth);
        }
    }

    [Test]
    public async Task FindBestMove_AfterReturning_NeverReportsAgain()
    {
        var clock = new FakeTimeProvider();
        var reports = new List<SearchReport>();

        Engine(FailLowFen).FindBestMove(new SearchLimits(Depth: 4), new SearchReporting(reports.Add) { ProgressDelay = TimeSpan.Zero, Clock = clock });
        var reportsAtReturn = reports.Count;
        clock.Advance(TimeSpan.FromSeconds(10));

        await Assert.That(reports.OfType<SearchReport.Progress>()).IsNotEmpty();
        await Assert.That(reports.Count).IsEqualTo(reportsAtReturn);
    }

    private static VeloceEngine Engine(string fen)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(fen));
        return engine;
    }

    private static string Describe(SearchLine[] lines)
    {
        return string.Join(" | ", lines.Select(line => $"{line.Score} {string.Join(' ', line.PrincipalVariation)}"));
    }

    private static List<(int Start, int End)> ConsecutiveRuns(List<int> numbers)
    {
        var runs = new List<(int Start, int End)>();
        foreach (var number in numbers)
        {
            if (runs.Count > 0 && number == runs[^1].End + 1)
            {
                runs[^1] = (runs[^1].Start, number);
            }
            else
            {
                runs.Add((number, number));
            }
        }

        return runs;
    }
}
