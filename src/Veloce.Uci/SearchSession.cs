using System.Diagnostics.CodeAnalysis;
using ChessLite.Movement;
using Veloce.Engine;

namespace Veloce.Uci;

internal enum BestMoveDelivery
{
    OnCompletion,
    OnStop,
}

internal sealed class SearchSession(
    UciWriter output,
    VeloceEngine engine,
    Func<SearchLimits, SearchReporting, CancellationToken, SearchResult>? search = null)
{
    private readonly UciWriter _output = output;
    private readonly Func<SearchLimits, SearchReporting, CancellationToken, SearchResult> _search = search ?? engine.FindBestMove;
    private RunningSearch? _current;

    public async ValueTask StartAsync(SearchLimits limits, BestMoveDelivery delivery)
    {
        await StopAsync();
        _current = RunningSearch.Start(limits, delivery, onPonderHit: null, Complete);
    }

    public async ValueTask StartPonderAsync(SearchLimits onPonderHit, BestMoveDelivery deliveryAfterPonderHit)
    {
        await StopAsync();
        _current = RunningSearch.Start(
            onPonderHit with { Depth = null, Time = null },
            BestMoveDelivery.OnStop,
            new PonderHit(onPonderHit, deliveryAfterPonderHit),
            Complete);
    }

    public async ValueTask PonderHitAsync()
    {
        if (_current is not { } pondering || !pondering.TryTakePonderHit(out var hit))
        {
            return;
        }

        await StopAsync();
        _current = RunningSearch.Start(hit.Limits, hit.Delivery, onPonderHit: null, Complete);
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
        var resultLines = RunSearch(search.Limits, search.Token);
        if (search.Delivery == BestMoveDelivery.OnStop)
        {
            search.Token.WaitHandle.WaitOne();
        }

        if (search.SupersededByPonderHit)
        {
            return;
        }

        foreach (var line in resultLines)
        {
            _output.WriteLine(line);
        }

        _output.Flush();
    }

    private string[] RunSearch(SearchLimits limits, CancellationToken cancellationToken)
    {
        try
        {
            var result = _search(limits, new SearchReporting(WriteReport), cancellationToken);
            return [.. UciFormatting.FormatInfoLines(result), UciFormatting.FormatBestMove(result)];
        }
        catch (Exception exception)
        {
            return [UciFormatting.FormatInfoString(exception.Message), $"bestmove {FirstLegalMove()}"];
        }
    }

    private void WriteReport(SearchReport report)
    {
        foreach (var line in UciFormatting.FormatReport(report))
        {
            _output.WriteLine(line);
        }

        _output.Flush();
    }

    private string FirstLegalMove()
    {
        Span<Move> moves = stackalloc Move[218];
        return engine.WriteLegalMoves(moves) > 0 ? UciFormatting.FormatMove(moves[0]) : "0000";
    }

    private sealed record PonderHit(SearchLimits Limits, BestMoveDelivery Delivery);

    private sealed class RunningSearch
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly PonderHit? _onPonderHit;
        private volatile bool _supersededByPonderHit;

        private RunningSearch(SearchLimits limits, BestMoveDelivery delivery, PonderHit? onPonderHit)
        {
            Limits = limits;
            Delivery = delivery;
            _onPonderHit = onPonderHit;
        }

        public SearchLimits Limits { get; }

        public BestMoveDelivery Delivery { get; }

        public Task Completion { get; private set; } = Task.CompletedTask;

        public CancellationToken Token => _stop.Token;

        public bool SupersededByPonderHit => _supersededByPonderHit;

        public static RunningSearch Start(SearchLimits limits, BestMoveDelivery delivery, PonderHit? onPonderHit, Action<RunningSearch> complete)
        {
            var search = new RunningSearch(limits, delivery, onPonderHit);
            search.Completion = Task.Factory.StartNew(() => complete(search), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return search;
        }

        public bool TryTakePonderHit([NotNullWhen(true)] out PonderHit? hit)
        {
            hit = _onPonderHit;
            if (hit is null)
            {
                return false;
            }

            _supersededByPonderHit = true;
            return true;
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
            }
        }
    }
}
