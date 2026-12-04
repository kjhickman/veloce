using ChessLite.Movement;
using Veloce.Engine;

namespace Veloce.Uci;

internal sealed class SearchSession(
    UciWriter output,
    VeloceEngine engine,
    Func<SearchSettings, Action<SearchInfo>, CancellationToken, SearchResult>? search = null)
{
    private readonly Lock _stateLock = new();
    private readonly UciWriter _output = output;
    private readonly Func<SearchSettings, Action<SearchInfo>, CancellationToken, SearchResult> _search = search ?? engine.FindBestMove;
    private Task? _activeSearch;
    private CancellationTokenSource? _activeSearchCancellation;
    private int _activeSearchId;
    private bool _suppressBestMove;

    public SearchSettings? PendingPonderSettings { get; set; }

    public async ValueTask StartAsync(SearchSettings settings)
    {
        await StopAsync();

        lock (_stateLock)
        {
            _activeSearchCancellation = new CancellationTokenSource();
            var searchCancellation = _activeSearchCancellation;
            var searchId = ++_activeSearchId;
            _activeSearch = Task.Run(() => CompleteSearch(settings, searchCancellation, searchId), CancellationToken.None);
        }
    }

    public async ValueTask StopAsync(bool emitBestMove = true)
    {
        Task? activeSearch;
        lock (_stateLock)
        {
            PendingPonderSettings = null;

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
        SearchSettings settings,
        CancellationTokenSource searchCancellation,
        int searchId)
    {
        try
        {
            var resultLines = RunSearch(settings, searchCancellation.Token);
            if (settings.Infinite)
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

    private string[] RunSearch(SearchSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            var result = _search(settings, info =>
            {
                _output.WriteLine(UciFormatting.FormatSearchInfo(info));
                _output.Flush();
            }, cancellationToken);

            return [UciFormatting.FormatSearchResult(result), UciFormatting.FormatBestMove(result)];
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
