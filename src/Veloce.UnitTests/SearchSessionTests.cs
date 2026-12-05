using ChessLite;
using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Uci;
using Veloce.Uci.Commands;

namespace Veloce.UnitTests;

public class SearchSessionTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(20);
    private static readonly SearchLimits ClockLimits = new(Time: new TimeBudget(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)));

    [Test]
    public async Task PonderHit_WhileRunning_ReleasesOnCompletion()
    {
        using var search = new GatedSearch(Result("e2e4"));
        var writer = new StringWriter();
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), search.Search);

        await session.StartAsync(ClockLimits, BestMoveDelivery.OnCompletion, ponder: true);
        await search.Entered.WaitAsync(Watchdog);
        session.PonderHit();
        session.PonderHit();
        var bestMovesWhileRunning = BestMoves(writer);
        search.Release();
        await session.SearchWork.WaitAsync(Watchdog);

        await Assert.That(bestMovesWhileRunning).IsEmpty();
        await Assert.That(BestMoves(writer)).IsEquivalentTo(["bestmove e2e4"]);
        await Assert.That(search.Calls).IsEqualTo(1);
        await Assert.That(search.ClockStarts).IsEqualTo(1);
        await Assert.That(search.StoppedOnReturn).IsFalse();
    }

    [Test]
    public async Task PonderHit_AfterCompletion_DeliversHeldBestMove()
    {
        var calls = 0;
        var writer = new StringWriter();
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), (_, _, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return Result("e2e4");
        });

        await session.StartAsync(ClockLimits, BestMoveDelivery.OnCompletion, ponder: true);
        await session.SearchWork.WaitAsync(Watchdog);
        var bestMovesBeforeHit = BestMoves(writer);
        session.PonderHit();
        var bestMovesAfterHit = BestMoves(writer);
        session.PonderHit();
        await session.StopAsync();

        await Assert.That(bestMovesBeforeHit).IsEmpty();
        await Assert.That(bestMovesAfterHit).IsEquivalentTo(["bestmove e2e4"]);
        await Assert.That(BestMoves(writer)).IsEquivalentTo(["bestmove e2e4"]);
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task UntimedPonderHit_WaitsForStop(bool hitWhileRunning)
    {
        using var search = new GatedSearch(Result("e2e4"));
        var writer = new StringWriter();
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), search.Search);

        await session.StartAsync(new SearchLimits(), BestMoveDelivery.OnStop, ponder: true);
        await search.Entered.WaitAsync(Watchdog);
        if (hitWhileRunning)
        {
            session.PonderHit();
        }

        search.Release();
        await session.SearchWork.WaitAsync(Watchdog);
        if (!hitWhileRunning)
        {
            session.PonderHit();
        }

        var bestMovesBeforeStop = BestMoves(writer);
        await session.StopAsync();

        await Assert.That(bestMovesBeforeStop).IsEmpty();
        await Assert.That(BestMoves(writer)).IsEquivalentTo(["bestmove e2e4"]);
        await Assert.That(search.Calls).IsEqualTo(1);
        await Assert.That(search.StoppedOnReturn).IsFalse();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task StopAndPonderHit_DeliverExactlyOnce(bool stopFirst)
    {
        using var search = new GatedSearch(Result("e2e4"));
        var writer = new StringWriter();
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), search.Search);

        await session.StartAsync(ClockLimits, BestMoveDelivery.OnCompletion, ponder: true);
        await search.Entered.WaitAsync(Watchdog);
        ValueTask stopping;
        if (stopFirst)
        {
            stopping = session.StopAsync();
            session.PonderHit();
        }
        else
        {
            session.PonderHit();
            stopping = session.StopAsync();
        }

        await stopping.AsTask().WaitAsync(Watchdog);
        session.PonderHit();

        await Assert.That(BestMoves(writer)).IsEquivalentTo(["bestmove e2e4"]);
        await Assert.That(search.Calls).IsEqualTo(1);
        await Assert.That(search.ClockStarts).IsEqualTo(stopFirst ? 0 : 1);
    }

    [Test]
    public async Task SecondGo_ReleasesHeldResultBeforeSearching()
    {
        var calls = 0;
        string[]? bestMovesAtSecondSearch = null;
        var writer = new StringWriter();
        var session = new SearchSession(new UciWriter(writer), new VeloceEngine(), (_, _, _, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                return Result("e2e4");
            }

            bestMovesAtSecondSearch = BestMoves(writer);
            return Result("d2d4");
        });

        await session.StartAsync(ClockLimits, BestMoveDelivery.OnCompletion, ponder: true);
        await session.SearchWork.WaitAsync(Watchdog);
        await session.StartAsync(new SearchLimits(Depth: 1));
        await session.SearchWork.WaitAsync(Watchdog);
        session.PonderHit();

        await Assert.That(bestMovesAtSecondSearch).IsEquivalentTo(["bestmove e2e4"]);
        await Assert.That(BestMoves(writer)).IsEquivalentTo(["bestmove e2e4", "bestmove d2d4"]);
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

        await session.StartAsync(new SearchLimits(Depth: 1));
        await session.StopAsync();

        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await Assert.That(lines).Contains("info string search exploded");
        await Assert.That(lines[^1]).IsEqualTo(expectedBestMove);
    }

    private static SearchResult Result(string uciMove)
    {
        return new SearchResult(1, 1, new Score(0), 1, TimeSpan.Zero, 0, [TestMoves.Find(new Game(), uciMove)]);
    }

    private static string[] BestMoves(StringWriter writer)
    {
        return writer.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith("bestmove ", StringComparison.Ordinal))
            .ToArray();
    }

    private sealed class GatedSearch(SearchResult result) : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;
        private int _clockStarts;

        public Task Entered => _entered.Task;

        public int Calls => Volatile.Read(ref _calls);

        public int ClockStarts => Volatile.Read(ref _clockStarts);

        public bool StoppedOnReturn { get; private set; }

        public SearchResult Search(SearchLimits limits, Action<SearchResult> onDepthCompleted, CancellationToken stop, SearchClockStart? clockStart)
        {
            Interlocked.Increment(ref _calls);
            using var registration = clockStart?.Register(_ => Interlocked.Increment(ref _clockStarts)) ?? default;
            _entered.TrySetResult();
            WaitHandle.WaitAny([_release.WaitHandle, stop.WaitHandle]);
            StoppedOnReturn = stop.IsCancellationRequested;
            return result;
        }

        public void Release() => _release.Set();

        public void Dispose() => Release();
    }
}
