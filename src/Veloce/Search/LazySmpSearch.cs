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
    private readonly QuietHistory?[] _histories = new QuietHistory?[MaxThreadCount];
    private readonly PawnCorrectionHistory?[] _corrections = new PawnCorrectionHistory?[MaxThreadCount];
    private int _threadCount = MinThreadCount;

    public int ThreadCount => Volatile.Read(ref _threadCount);

    public int HashFull => _transpositions.HashFull;

    public static int MaximumThreadCount => MaxThreadCount;

    public void ClearHash()
    {
        _transpositions.Clear();
    }

    public void ClearHistory()
    {
        foreach (var history in _histories)
        {
            history?.Clear();
        }

        foreach (var corrections in _corrections)
        {
            corrections?.Clear();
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
        CancellationToken cancellationToken = default)
    {
        _transpositions.NewSearch();

        using var deadline = new SearchDeadline(cancellationToken, limits.Nodes, limits.Time?.Hard);

        var mainGame = game.Clone();
        var tablebases = SearchTablebases.At(mainGame, probing);
        deadline.CountRootTablebaseHits(tablebases.RootHits);

        var helpers = new Task<SearchResult>[ThreadCount - 1];
        for (var i = 0; i < helpers.Length; i++)
        {
            var helperGame = game.Clone();
            var helperNumber = i + 1;
            var helperHistory = GetHistory(helperNumber);
            var helperCorrections = GetCorrections(helperNumber);
            helpers[i] = Task.Factory.StartNew(
                () => IterativeDeepening.Helper(_transpositions, helperHistory, helperCorrections, network, helperNumber).FindBestMove(helperGame, limits, tablebases, deadline),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        SearchResult mainResult;
        try
        {
            mainResult = IterativeDeepening.Main(_transpositions, GetHistory(0), GetCorrections(0), network, reporting).FindBestMove(mainGame, limits, tablebases, deadline);
        }
        finally
        {
            deadline.Expire();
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

    private QuietHistory GetHistory(int threadNumber) => _histories[threadNumber] ??= new QuietHistory();

    private PawnCorrectionHistory GetCorrections(int threadNumber) => _corrections[threadNumber] ??= new PawnCorrectionHistory();
}
