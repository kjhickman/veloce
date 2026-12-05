using ChessLite.Movement;
using Veloce.Engine;
using Veloce.Uci.Commands;

namespace Veloce.Uci;

internal sealed class SearchSession(
    UciWriter output,
    VeloceEngine engine,
    Func<SearchLimits, Action<SearchResult>, CancellationToken, SearchClockStart?, SearchResult>? search = null)
{
    private abstract record Hold;

    private sealed record UntilStop : Hold;

    private sealed record UntilPonderHit(BestMoveDelivery Delivery) : Hold;

    private abstract record State;

    private sealed record Running(Task Work, CancellationTokenSource Stop, SearchClockStart? Clock, Hold? Hold) : State;

    private sealed record Finished(Hold Hold, string[] Lines) : State;

    private readonly Lock _stateLock = new();
    private readonly UciWriter _output = output;
    private readonly Func<SearchLimits, Action<SearchResult>, CancellationToken, SearchClockStart?, SearchResult> _search = search ?? engine.FindBestMove;
    private State? _state;

    internal Task SearchWork
    {
        get
        {
            lock (_stateLock)
            {
                return (_state as Running)?.Work ?? Task.CompletedTask;
            }
        }
    }

    public async ValueTask StartAsync(SearchLimits limits, BestMoveDelivery delivery = BestMoveDelivery.OnCompletion, bool ponder = false)
    {
        await StopAsync();

        lock (_stateLock)
        {
            var stop = new CancellationTokenSource();
            var clock = ponder && limits.Time is not null ? new SearchClockStart() : null;
            Hold? hold = ponder ? new UntilPonderHit(delivery) : StopHold(delivery);
            var work = Task.Run(() => CompleteSearch(limits, stop.Token, clock), CancellationToken.None);
            _state = new Running(work, stop, clock, hold);
        }
    }

    public void PonderHit()
    {
        lock (_stateLock)
        {
            switch (_state)
            {
                case Running { Hold: UntilPonderHit hit } running:
                    _state = running with { Hold = StopHold(hit.Delivery) };
                    running.Clock?.Start();
                    break;

                case Finished { Hold: UntilPonderHit hit } finished:
                    if (StopHold(hit.Delivery) is { } hold)
                    {
                        _state = finished with { Hold = hold };
                    }
                    else
                    {
                        Release(finished.Lines);
                    }

                    break;
            }
        }
    }

    public ValueTask StopAsync()
    {
        lock (_stateLock)
        {
            switch (_state)
            {
                case Running running:
                    _state = running with { Hold = null };
                    running.Stop.Cancel();
                    return new ValueTask(running.Work);

                case Finished finished:
                    Release(finished.Lines);
                    break;
            }

            return ValueTask.CompletedTask;
        }
    }

    private void CompleteSearch(SearchLimits limits, CancellationToken stop, SearchClockStart? clock)
    {
        string[]? lines = null;
        try
        {
            lines = RunSearch(limits, stop, clock);
        }
        finally
        {
            lock (_stateLock)
            {
                var running = (Running)_state!;
                running.Clock?.Dispose();
                running.Stop.Dispose();
                if (lines is null)
                {
                    _state = null;
                }
                else if (running.Hold is { } hold)
                {
                    _state = new Finished(hold, lines);
                }
                else
                {
                    Release(lines);
                }
            }
        }
    }

    private void Release(string[] lines)
    {
        _state = null;
        foreach (var line in lines)
        {
            _output.WriteLine(line);
        }

        _output.Flush();
    }

    private static Hold? StopHold(BestMoveDelivery delivery)
    {
        return delivery == BestMoveDelivery.OnStop ? new UntilStop() : null;
    }

    private string[] RunSearch(SearchLimits limits, CancellationToken stop, SearchClockStart? clock)
    {
        try
        {
            var result = _search(limits, info =>
            {
                _output.WriteLine(UciFormatting.FormatInfo(info));
                _output.Flush();
            }, stop, clock);

            return [UciFormatting.FormatInfo(result), UciFormatting.FormatBestMove(result)];
        }
        catch (Exception exception)
        {
            return [UciFormatting.FormatInfoString(exception.Message), $"bestmove {FirstLegalMove()}"];
        }
    }

    private string FirstLegalMove()
    {
        Span<Move> moves = stackalloc Move[218];
        return engine.WriteLegalMoves(moves) > 0 ? UciFormatting.FormatMove(moves[0]) : "0000";
    }
}
