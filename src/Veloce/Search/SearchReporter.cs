using ChessLite.Movement;
using Veloce.Engine;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class SearchReporter : IDisposable
{
    private readonly Lock _lock = new();
    private readonly Action<SearchReport> _onReport;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _progressDelay;
    private readonly TranspositionTable _transpositions;
    private readonly Negamax _negamax;
    private readonly long _start;
    private bool _stopped;

    public SearchReporter(SearchReporting reporting, TranspositionTable transpositions, Negamax negamax)
    {
        _onReport = reporting.OnReport;
        _clock = reporting.Clock;
        _progressDelay = reporting.ProgressDelay;
        _transpositions = transpositions;
        _negamax = negamax;
        _start = _clock.GetTimestamp();
    }

    private bool IsLive => _clock.GetElapsedTime(_start) >= _progressDelay;

    public void ReportDepthCompleted(int depth, SearchLine[] lines)
    {
        Emit(new SearchReport.DepthCompleted(Measure(depth, lines)));
    }

    public void ReportCurrentMove(int depth, Move move, int number)
    {
        if (IsLive)
        {
            Emit(new SearchReport.CurrentMove(depth, move, number));
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _stopped = true;
        }
    }

    private SearchResult Measure(int depth, SearchLine[] lines)
    {
        return new SearchResult(depth, _negamax.SelectiveDepth, ReadNodes(), _clock.GetElapsedTime(_start), _transpositions.HashFull, lines);
    }

    private long ReadNodes() => _negamax.Nodes;

    private void Emit(SearchReport report)
    {
        lock (_lock)
        {
            if (!_stopped)
            {
                _onReport(report);
            }
        }
    }
}
