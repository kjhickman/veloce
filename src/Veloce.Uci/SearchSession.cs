using ChessLite.Movement;
using Veloce.Engine;

namespace Veloce.Uci;

internal sealed class SearchSession(
    UciWriter output,
    VeloceEngine engine,
    Func<SearchLimits, SearchReporting, CancellationToken, SearchResult>? search = null)
{
    private readonly Lock _stateLock = new();
    private readonly UciWriter _output = output;
    private readonly Func<SearchLimits, SearchReporting, CancellationToken, SearchResult> _search = search ?? engine.FindBestMove;
    private Task? _activeSearch;
    private CancellationTokenSource? _activeSearchCancellation;
    private int _activeSearchId;
    private bool _suppressBestMove;

    public (SearchLimits Limits, bool WaitForStop)? PendingPonderHit { get; set; }

    public async ValueTask StartAsync(SearchLimits limits, bool waitForStop = false)
    {
        await StopAsync();

        lock (_stateLock)
        {
            _activeSearchCancellation = new CancellationTokenSource();
            var searchCancellation = _activeSearchCancellation;
            var searchId = ++_activeSearchId;
            _activeSearch = Task.Run(() => CompleteSearch(limits, waitForStop, searchCancellation, searchId), CancellationToken.None);
        }
    }

    public Task WaitForSearchAsync()
    {
        lock (_stateLock)
        {
            return _activeSearch ?? Task.CompletedTask;
        }
    }

    public async ValueTask StopAsync(bool emitBestMove = true)
    {
        Task? activeSearch;
        lock (_stateLock)
        {
            PendingPonderHit = null;

            if (!emitBestMove)
            {
                _suppressBestMove = true;
            }

            _activeSearchCancellation?.Cancel();
            activeSearch = _activeSearch;
        }

        if (activeSearch is null)
        {
            return;
        }

        await activeSearch;
    }

    private void CompleteSearch(
        SearchLimits limits,
        bool waitForStop,
        CancellationTokenSource searchCancellation,
        int searchId)
    {
        try
        {
            var resultLines = RunSearch(limits, searchCancellation.Token);
            if (waitForStop)
            {
                searchCancellation.Token.WaitHandle.WaitOne();
            }

            bool suppressBestMove;
            lock (_stateLock)
            {
                suppressBestMove = _suppressBestMove;
                _suppressBestMove = false;
            }

            if (!suppressBestMove)
            {
                foreach (var line in resultLines)
                {
                    _output.WriteLine(line);
                }

                _output.Flush();
            }
        }
        finally
        {
            lock (_stateLock)
            {
                if (searchId == _activeSearchId && ReferenceEquals(searchCancellation, _activeSearchCancellation))
                {
                    _activeSearch = null;
                    _activeSearchCancellation = null;
                    searchCancellation.Dispose();
                }
            }
        }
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
}
