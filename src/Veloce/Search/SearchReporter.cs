using System.Diagnostics;
using Veloce.Engine;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class SearchReporter : IDisposable
{
    private readonly Lock _lock = new();
    private readonly Action<SearchReport> _onReport;
    private readonly TranspositionTable _transpositions;
    private readonly Negamax _negamax;
    private readonly long _start;
    private bool _stopped;

    public SearchReporter(SearchReporting reporting, TranspositionTable transpositions, Negamax negamax)
    {
        _onReport = reporting.OnReport;
        _transpositions = transpositions;
        _negamax = negamax;
        _start = Stopwatch.GetTimestamp();
    }

    public void ReportDepthCompleted(int depth, SearchLine[] lines)
    {
        Emit(new SearchReport.DepthCompleted(Measure(depth, lines)));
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
        return new SearchResult(depth, _negamax.SelectiveDepth, ReadNodes(), Stopwatch.GetElapsedTime(_start), _transpositions.HashFull, lines);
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
