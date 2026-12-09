using ChessLite;
using ChessLite.Movement;
using Veloce.Engine;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class SearchReporter : IDisposable
{
    private static readonly TimeSpan ProgressPeriod = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly Action<SearchReport> _onReport;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _progressDelay;
    private readonly TranspositionTable _transpositions;
    private readonly Negamax _negamax;
    private readonly SearchTablebases _tablebases;
    private readonly SearchDeadline _deadline;
    private readonly long _start;
    private readonly ITimer _progressTimer;
    private bool _stopped;

    public SearchReporter(SearchReporting reporting, TranspositionTable transpositions, Negamax negamax, SearchTablebases tablebases, SearchDeadline deadline)
    {
        _onReport = reporting.OnReport;
        _clock = reporting.Clock;
        _progressDelay = reporting.ProgressDelay;
        _transpositions = transpositions;
        _negamax = negamax;
        _tablebases = tablebases;
        _deadline = deadline;
        _start = _clock.GetTimestamp();
        _progressTimer = _clock.CreateTimer(_ => ReportProgress(), null, _progressDelay, ProgressPeriod);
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

    public void ReportFailLow(int depth, int failSoftScore, Move[] previousPrincipalVariation)
    {
        if (IsLive)
        {
            EmitWindowFailed(depth, new Score(failSoftScore, ScoreBound.Upper), previousPrincipalVariation);
        }
    }

    public void ReportFailHigh(int depth, int failSoftScore, Move cuttingMove, Game game)
    {
        if (IsLive)
        {
            EmitWindowFailed(depth, new Score(failSoftScore, ScoreBound.Lower), IterativeDeepening.BuildPrincipalVariation(_transpositions, game, cuttingMove));
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _stopped = true;
        }

        _progressTimer.Dispose();
    }

    private void ReportProgress()
    {
        Emit(new SearchReport.Progress(ReadNodes(), _clock.GetElapsedTime(_start), _transpositions.HashFull) { TablebaseHits = _deadline.TablebaseHits });
    }

    private void EmitWindowFailed(int depth, Score bound, Move[] principalVariation)
    {
        Emit(new SearchReport.WindowFailed(Measure(depth, [new SearchLine(bound, principalVariation)])));
    }

    private SearchResult Measure(int depth, SearchLine[] lines)
    {
        return new SearchResult(depth, _negamax.SelectiveDepth, ReadNodes(), _clock.GetElapsedTime(_start), _transpositions.HashFull, _tablebases.Reported(lines)) { TablebaseHits = _deadline.TablebaseHits };
    }

    private long ReadNodes() => _deadline.Nodes;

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
