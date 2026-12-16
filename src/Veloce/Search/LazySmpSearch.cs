using ChessLite;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class LazySmpSearch
{
    private const int MinThreadCount = 1;
    private const int MaxThreadCount = 128;
    private readonly TranspositionTable _transpositions = new();
    private readonly SearchWorker?[] _workers = new SearchWorker?[MaxThreadCount];
    private int _threadCount = MinThreadCount;
    private int _searching;

    public int ThreadCount => Volatile.Read(ref _threadCount);

    public int HashFull => _transpositions.HashFull;

    public static int MaximumThreadCount => MaxThreadCount;

    public void ClearHash()
    {
        _transpositions.Clear();
    }

    public void ClearHistory()
    {
        foreach (var worker in _workers)
        {
            worker?.ClearHistory();
        }
    }

    public void SetHashSize(int megabytes)
    {
        _transpositions.Resize(megabytes);
    }

    public void SetThreadCount(int threadCount)
    {
        Volatile.Write(ref _threadCount, Math.Clamp(threadCount, MinThreadCount, MaxThreadCount));
    }

    public SearchResult FindBestMove(
        Game game,
        Network network,
        SearchLimits limits,
        SyzygyProbing? probing,
        SearchReporting? reporting = null,
        CancellationToken cancellationToken = default,
        CancellationToken? ponderHit = null)
    {
        using var onlySearch = EnterOnlySearch();
        _transpositions.NewSearch();

        using var deadline = new SearchDeadline(cancellationToken, limits.Nodes, limits.Time?.Hard, ponderHit);

        var mainGame = game.Clone();
        var tablebases = SearchTablebases.At(mainGame, probing);
        deadline.CountRootTablebaseHits(tablebases.RootHits);

        var threadCount = ThreadCount;
        var helpers = new List<Task<SearchResult>>(threadCount - 1);
        SearchResult mainResult;
        try
        {
            for (var helperNumber = 1; helperNumber < threadCount; helperNumber++)
            {
                var helperGame = game.Clone();
                var helper = Worker(helperNumber);
                helpers.Add(Task.Factory.StartNew(
                    () => helper.FindBestMove(helperGame, network, limits, tablebases, deadline, reporting: null),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default));
            }

            mainResult = Worker(0).FindBestMove(mainGame, network, limits, tablebases, deadline, reporting);
        }
        finally
        {
            deadline.Expire();
            Task.WhenAll(helpers.ToArray<Task>()).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
        }

        var bestResult = mainResult;
        foreach (var helper in helpers)
        {
            try
            {
                var helperResult = helper.GetAwaiter().GetResult();
                if (helperResult.Depth > bestResult.Depth)
                {
                    bestResult = helperResult;
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        return bestResult with { Nodes = deadline.Nodes, TablebaseHits = deadline.TablebaseHits, HashFull = HashFull };
    }

    private SearchWorker Worker(int threadNumber) => _workers[threadNumber] ??= new SearchWorker(_transpositions, threadNumber);

    private OnlySearch EnterOnlySearch()
    {
        if (Interlocked.Exchange(ref _searching, 1) == 1)
        {
            throw new InvalidOperationException("A search is already running on this engine.");
        }

        return new OnlySearch(this);
    }

    private readonly struct OnlySearch(LazySmpSearch search) : IDisposable
    {
        public void Dispose() => Volatile.Write(ref search._searching, 0);
    }
}
