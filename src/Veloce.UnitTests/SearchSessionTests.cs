using System.Text.RegularExpressions;
using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using Microsoft.Extensions.Time.Testing;
using Veloce.Engine;
using Veloce.Uci;
using Veloce.Uci.Commands;

namespace Veloce.UnitTests;

public class SearchSessionTests
{
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HoldWindow = TimeSpan.FromMilliseconds(200);

    [Test]
    public async Task WaitForSearchAsync_WaitsForBestMoveWithoutCancelling()
    {
        using var writer = new StringWriter();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var move = TestMoves.Find(new Game(), "e2e4");
        var result = new SearchResult(1, 1, 1, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [move])]);
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), (_, _, token, _) =>
        {
            started.SetResult(token);
            release.Task.GetAwaiter().GetResult();
            return result;
        });

        await session.StartAsync(new SearchLimits(Depth: 1), BestMoveDelivery.OnCompletion);
        var cancellation = await started.Task;
        var join = session.WaitForSearchAsync();
        var completedBeforeRelease = join.IsCompleted;
        release.SetResult();
        await join;

        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await Assert.That(completedBeforeRelease).IsFalse();
        await Assert.That(cancellation.IsCancellationRequested).IsFalse();
        await Assert.That(lines[^1]).IsEqualTo("bestmove e2e4");
        await Assert.That(session.WaitForSearchAsync().IsCompleted).IsTrue();
    }

    [Test]
    [Arguments(SearchReportingTests.FailLowFen, "upperbound")]
    [Arguments(SearchReportingTests.FailHighFen, "lowerbound")]
    public async Task Search_WithZeroProgressDelay_PrintsCurrentMovesAndFailedBoundBeforeBestMove(string fen, string bound)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(fen));
        using var writer = new StringWriter();
        var output = new UciWriter(writer);
        var session = new SearchSession(output, engine, (limits, reporting, token, _) =>
            engine.FindBestMove(limits, reporting with { ProgressDelay = TimeSpan.Zero }, token));

        await GoCommand.HandleAsync(engine, session, output, new UciOptions(engine), ["go", "depth", "8"]);
        await session.WaitForSearchAsync();

        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await Assert.That(lines.Any(line => Regex.IsMatch(line, "^info depth [1-8] currmove [a-h][1-8][a-h][1-8][qrbn]? currmovenumber [1-9][0-9]*$"))).IsTrue();
        await Assert.That(lines[..^2].Any(line => Regex.IsMatch(line, $"^info depth [2-8] seldepth \\d+ multipv 1 score (cp|mate) -?\\d+ {bound} nodes \\d+ .* pv "))).IsTrue();
        await Assert.That(lines[^1]).StartsWith("bestmove ");
    }

    [Test]
    public async Task Stop_DuringInfiniteSearch_PrintsProgressOnlyBeforeBestMove()
    {
        var engine = TestNetworks.MaterialEngine();
        var clock = new FakeTimeProvider();
        using var writer = new StringWriter();
        var output = new UciWriter(writer);
        var searching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new SearchSession(output, engine, (limits, reporting, token, _) =>
            engine.FindBestMove(limits, reporting with
            {
                ProgressDelay = TimeSpan.Zero,
                Clock = clock,
                OnReport = report =>
                {
                    reporting.OnReport(report);
                    if (report is SearchReport.CurrentMove)
                    {
                        searching.TrySetResult();
                    }
                },
            }, token));

        await GoCommand.HandleAsync(engine, session, output, new UciOptions(engine), ["go", "infinite"]);
        await searching.Task.WaitAsync(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromSeconds(1));
        await session.StopAsync();
        var linesAtStop = writer.ToString();
        clock.Advance(TimeSpan.FromSeconds(5));

        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await Assert.That(lines.Count(line => line.StartsWith("info nodes ", StringComparison.Ordinal))).IsGreaterThanOrEqualTo(2);
        await Assert.That(writer.ToString()).IsEqualTo(linesAtStop);
        await Assert.That(lines[^1]).StartsWith("bestmove ");
    }

    [Test]
    [Arguments("4k1r1/8/8/8/1P6/8/r7/7K w - - 0 1", "bestmove b4b5")]
    [Arguments("4k1r1/8/8/8/8/8/r7/7K w - - 0 1", "bestmove 0000")]
    public async Task ThrowingSearch_ReportsErrorAndStillSendsBestMove(string fen, string expectedBestMove)
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse(fen));
        var writer = new StringWriter();
        var session = new SearchSession(new UciWriter(writer), engine, (_, _, _, _) => throw new InvalidOperationException("search exploded"));

        await session.StartAsync(new SearchLimits(Depth: 1), BestMoveDelivery.OnCompletion);
        await session.StopAsync();

        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await Assert.That(lines).Contains("info string search exploded");
        await Assert.That(lines[^1]).IsEqualTo(expectedBestMove);
    }

    [Test]
    public async Task PonderHit_ContinuesThePonderSearchAndPrintsOneBestMove()
    {
        using var writer = new StringWriter();
        var move = TestMoves.Find(new Game(), "e2e4");
        var searched = new List<SearchLimits>();
        var pondering = new TaskCompletionSource<CancellationToken?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), (limits, _, _, ponderHit) =>
        {
            lock (searched)
            {
                searched.Add(limits);
            }

            pondering.SetResult(ponderHit);
            ponderHit?.WaitHandle.WaitOne();
            return Result(move);
        });
        var ponderLimits = new SearchLimits(Depth: 3, Time: new TimeBudget.Fixed(TimeSpan.FromSeconds(1)), Nodes: 50);

        await session.StartPonderAsync(ponderLimits, BestMoveDelivery.OnCompletion);
        var signal = await pondering.Task.WaitAsync(SearchTimeout);
        var signalledBeforePonderHit = signal?.IsCancellationRequested;
        session.PonderHit();
        await session.WaitForSearchAsync().WaitAsync(SearchTimeout);
        session.PonderHit();
        await session.StopAsync();

        await Assert.That(signalledBeforePonderHit).IsFalse();
        await Assert.That(searched).IsEquivalentTo(new[] { ponderLimits });
        await Assert.That(BestMoveLines(writer)).IsEquivalentTo(new[] { "bestmove e2e4" });
    }

    [Test]
    public async Task PonderSearch_CompletingBeforePonderHit_HoldsBestMoveUntilPonderHit()
    {
        using var writer = new StringWriter();
        var move = TestMoves.Find(new Game(), "e2e4");
        var searched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), (_, _, _, _) =>
        {
            searched.SetResult();
            return Result(move);
        });

        await session.StartPonderAsync(new SearchLimits(Depth: 3), BestMoveDelivery.OnCompletion);
        await searched.Task.WaitAsync(SearchTimeout);
        await Task.Delay(HoldWindow);
        var bestMovesBeforePonderHit = BestMoveLines(writer);
        session.PonderHit();
        await session.WaitForSearchAsync().WaitAsync(SearchTimeout);

        await Assert.That(bestMovesBeforePonderHit).IsEmpty();
        await Assert.That(BestMoveLines(writer)).IsEquivalentTo(new[] { "bestmove e2e4" });
    }

    [Test]
    public async Task PonderHit_WhenBestMoveWaitsForStop_HoldsBestMoveUntilStop()
    {
        using var writer = new StringWriter();
        var move = TestMoves.Find(new Game(), "e2e4");
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), (_, _, _, _) => Result(move));

        await session.StartPonderAsync(new SearchLimits(), BestMoveDelivery.OnStop);
        session.PonderHit();
        await Task.Delay(HoldWindow);
        var bestMovesBeforeStop = BestMoveLines(writer);
        await session.StopAsync();

        await Assert.That(bestMovesBeforeStop).IsEmpty();
        await Assert.That(BestMoveLines(writer)).IsEquivalentTo(new[] { "bestmove e2e4" });
    }

    [Test]
    public async Task Stop_AfterPonderSearchCompletes_PrintsBestMoveAndIgnoresLaterPonderHit()
    {
        using var writer = new StringWriter();
        var move = TestMoves.Find(new Game(), "e2e4");
        var searches = 0;
        var searched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), (_, _, _, _) =>
        {
            Interlocked.Increment(ref searches);
            searched.SetResult();
            return Result(move);
        });

        await session.StartPonderAsync(new SearchLimits(Depth: 3), BestMoveDelivery.OnCompletion);
        await searched.Task.WaitAsync(SearchTimeout);
        await session.StopAsync();
        var bestMovesAtStop = BestMoveLines(writer);
        session.PonderHit();
        await session.StopAsync();

        await Assert.That(bestMovesAtStop).IsEquivalentTo(new[] { "bestmove e2e4" });
        await Assert.That(searches).IsEqualTo(1);
        await Assert.That(BestMoveLines(writer)).IsEquivalentTo(new[] { "bestmove e2e4" });
    }

    [Test]
    public async Task PonderHit_WithoutPonderSearch_LeavesTheRunningSearchAlone()
    {
        using var writer = new StringWriter();
        var move = TestMoves.Find(new Game(), "e2e4");
        var searches = 0;
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), (_, _, _, _) =>
        {
            Interlocked.Increment(ref searches);
            return Result(move);
        });

        session.PonderHit();
        var searchesBeforeAnyGo = searches;
        await session.StartAsync(new SearchLimits(), BestMoveDelivery.OnStop);
        session.PonderHit();
        await Task.Delay(HoldWindow);
        var bestMovesWhileSearching = BestMoveLines(writer);
        await session.StopAsync();

        await Assert.That(searchesBeforeAnyGo).IsEqualTo(0);
        await Assert.That(bestMovesWhileSearching).IsEmpty();
        await Assert.That(searches).IsEqualTo(1);
        await Assert.That(BestMoveLines(writer)).IsEquivalentTo(new[] { "bestmove e2e4" });
    }

    private static SearchResult Result(Move move)
    {
        return new SearchResult(1, 1, 1, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [move])]);
    }

    private static string[] BestMoveLines(StringWriter writer)
    {
        return [.. writer.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith("bestmove ", StringComparison.Ordinal))];
    }
}
