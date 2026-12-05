using ChessLite;
using Veloce.Engine;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class LazySmpSearch
{
    private const int MinThreadCount = 1;
    private const int MaxThreadCount = 128;
    private readonly TranspositionTable _transpositions = new();
    private int _threadCount = MinThreadCount;

    public int ThreadCount => Volatile.Read(ref _threadCount);

    public int HashFull => _transpositions.HashFull;

    public static int MaximumThreadCount => MaxThreadCount;

    public void ClearHash()
    {
        _transpositions.Clear();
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
        SearchLimits limits,
        Action<SearchResult>? onDepthCompleted = null,
        CancellationToken cancellationToken = default,
        SearchClockStart? clockStart = null)
    {
        _transpositions.NewSearch();

        using var deadline = new SearchDeadline(cancellationToken);
        if (limits.Time is { } budget)
        {
            if (clockStart is null)
            {
                deadline.Arm(budget);
            }
            else
            {
                deadline.ArmWhenStarted(clockStart, budget);
            }
        }

        var helpers = new Task<SearchResult>[ThreadCount - 1];
        for (var i = 0; i < helpers.Length; i++)
        {
            var helperGame = game.Clone();
            var helperNumber = i + 1;
            helpers[i] = Task.Run(
                () => IterativeDeepening.Helper(_transpositions, helperNumber).FindBestMove(helperGame, limits, null, deadline),
                CancellationToken.None);
        }

        SearchResult mainResult;
        try
        {
            mainResult = IterativeDeepening.Main(_transpositions).FindBestMove(game.Clone(), limits, onDepthCompleted, deadline);
        }
        finally
        {
            deadline.Expire();
        }

        var bestResult = mainResult;
        var nodes = mainResult.Nodes;
        foreach (var helper in helpers)
        {
            try
            {
                var helperResult = helper.GetAwaiter().GetResult();
                nodes += helperResult.Nodes;
                if (helperResult.Depth > bestResult.Depth)
                {
                    bestResult = helperResult;
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        return bestResult with { Nodes = nodes, HashFull = HashFull };
    }
}
