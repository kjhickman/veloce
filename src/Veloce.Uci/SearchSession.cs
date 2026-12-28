using ChessLite;
using ChessLite.Uci;
using Veloce.Engine;

namespace Veloce.Uci;

internal enum BestMoveDelivery
{
    OnCompletion,
    OnStop,
}

internal delegate SearchResult SessionSearch(SearchLimits limits, SearchReporting reporting, CancellationToken stop, CancellationToken? ponderHit);

internal sealed class SearchSession(
    UciWriter output,
    VeloceEngine engine,
    SessionSearch? search = null)
{
    private readonly UciWriter _output = output;
    private readonly SessionSearch _search = search ?? ((limits, reporting, stop, ponderHit) => ponderHit is { } hit
        ? engine.Ponder(limits, hit, reporting, stop)
        : engine.FindBestMove(limits, reporting, stop));
    private RunningSearch? _current;

    public async ValueTask StartAsync(SearchLimits limits, BestMoveDelivery delivery)
    {
        await StopAsync();
        _current = RunningSearch.Start(limits, delivery, Complete);
    }

    public async ValueTask StartPonderAsync(SearchLimits limits, BestMoveDelivery deliveryAfterPonderHit)
    {
        await StopAsync();
        _current = RunningSearch.StartPondering(limits, deliveryAfterPonderHit, Complete);
    }

    public void PonderHit()
    {
        _current?.PonderHit();
    }

    public async ValueTask StopAsync()
    {
        if (_current is not { } current)
        {
            return;
        }

        _current = null;
        await current.StopAsync();
    }

    public Task WaitForSearchAsync()
    {
        return _current?.Completion ?? Task.CompletedTask;
    }

    private void Complete(RunningSearch search)
    {
        var messages = RunSearch(search);
        search.HoldBestMoveUntilDue();

        foreach (var message in messages)
        {
            _output.Write(message);
        }

        _output.Flush();
    }

    private UciMessage[] RunSearch(RunningSearch search)
    {
        try
        {
            var result = _search(search.Limits, new SearchReporting(WriteReport), search.Stop, search.PonderHitSignal);
            return [.. UciFormatting.FormatInfoLines(result, engine.Chess960), UciFormatting.FormatBestMove(result, engine.Chess960)];
        }
        catch (Exception exception)
        {
            return [new UciMessage.Info { Text = exception.Message }, new UciMessage.BestMove(FirstLegalMove())];
        }
    }

    private void WriteReport(SearchReport report)
    {
        foreach (var info in UciFormatting.FormatReport(report, engine.Chess960))
        {
            _output.Write(info);
        }

        _output.Flush();
    }

    private string FirstLegalMove()
    {
        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        return engine.Game.Position.WriteLegalMoves(moves) > 0 ? UciFormatting.FormatMove(moves[0], engine.Chess960) : "0000";
    }

    private sealed class RunningSearch
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly CancellationTokenSource? _ponderHit;
        private readonly BestMoveDelivery _delivery;

        private RunningSearch(SearchLimits limits, BestMoveDelivery delivery, CancellationTokenSource? ponderHit)
        {
            Limits = limits;
            _delivery = delivery;
            _ponderHit = ponderHit;
        }

        public SearchLimits Limits { get; }

        public Task Completion { get; private set; } = Task.CompletedTask;

        public CancellationToken Stop => _stop.Token;

        public CancellationToken? PonderHitSignal => _ponderHit?.Token;

        public static RunningSearch Start(SearchLimits limits, BestMoveDelivery delivery, Action<RunningSearch> complete)
        {
            return Run(new RunningSearch(limits, delivery, ponderHit: null), complete);
        }

        public static RunningSearch StartPondering(SearchLimits limits, BestMoveDelivery deliveryAfterPonderHit, Action<RunningSearch> complete)
        {
            return Run(new RunningSearch(limits, deliveryAfterPonderHit, new CancellationTokenSource()), complete);
        }

        public void PonderHit()
        {
            _ponderHit?.Cancel();
        }

        public void HoldBestMoveUntilDue()
        {
            if (_ponderHit is { } ponderHit)
            {
                WaitHandle.WaitAny([ponderHit.Token.WaitHandle, _stop.Token.WaitHandle]);
            }

            if (_delivery == BestMoveDelivery.OnStop)
            {
                _stop.Token.WaitHandle.WaitOne();
            }
        }

        public async ValueTask StopAsync()
        {
            _stop.Cancel();
            try
            {
                await Completion;
            }
            finally
            {
                _stop.Dispose();
                _ponderHit?.Dispose();
            }
        }

        private static RunningSearch Run(RunningSearch search, Action<RunningSearch> complete)
        {
            search.Completion = Task.Factory.StartNew(() => complete(search), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return search;
        }
    }
}
