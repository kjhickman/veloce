using System.Diagnostics;
using ChessLite;
using ChessLite.Movement;
using Veloce.Engine;
using Veloce.Evaluation;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class IterativeDeepening
{
    private const int InitialAspirationWindow = 25;
    private const int MaxAspirationWindow = Score.Mate * 2;
    private static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly TranspositionTable _transpositions;
    private readonly int _rootMoveOffset;
    private readonly int _depthOffset;

    public IterativeDeepening(TranspositionTable transpositions, int rootMoveOffset = 0, int depthOffset = 0)
    {
        _transpositions = transpositions;
        _rootMoveOffset = rootMoveOffset;
        _depthOffset = depthOffset;
    }

    public SearchResult FindBestMove(
        Game game,
        SearchLimits limits,
        Action<SearchResult>? onDepthCompleted = null,
        CancellationToken cancellationToken = default)
    {
        var now = Stopwatch.GetTimestamp();
        var negamax = new Negamax(_transpositions, limits.Nodes ?? long.MaxValue);

        using var timeLimit = CreateTimeLimit(limits.MoveTime);
        using var linkedCancellation = timeLimit is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeLimit.Token);
        var effectiveCancellation = linkedCancellation?.Token ?? cancellationToken;

        if (game.IsSearchDraw(0))
        {
            return new SearchResult(0, 0, new Score(0), negamax.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, []);
        }

        Span<Move> moves = stackalloc Move[218];
        var moveCount = game.WriteLegalMoves(moves);
        if (moveCount == 0)
        {
            return new SearchResult(0, 0, new Score(Negamax.EvaluateTerminal(game, 0)), negamax.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, []);
        }

        var bestMove = moves[0];
        var bestScore = MaterialEvaluator.Evaluate(game.Position);
        var completedDepth = 0;
        Move[] principalVariation = [bestMove];
        var rootKey = Negamax.GetTranspositionKey(game);
        var diversifiedRootMove = _rootMoveOffset == 0 ? Move.NullMove : moves[_rootMoveOffset % moveCount];

        var maxDepth = Math.Max(1, limits.Depth ?? int.MaxValue);
        var startDepth = Math.Min(maxDepth, 1 + _depthOffset);
        for (var depth = startDepth; depth <= maxDepth; depth++)
        {
            try
            {
                effectiveCancellation.ThrowIfCancellationRequested();

                var rootTableMove = _transpositions.TryGet(rootKey, out var rootEntry)
                    ? rootEntry.Move.FindMatchingMove(moves, moveCount)
                    : Move.NullMove;
                var (depthBestMove, depthBestScore) = SearchRootWithAspiration(
                    negamax,
                    game,
                    moves,
                    moveCount,
                    depth,
                    bestMove,
                    bestScore,
                    rootTableMove,
                    diversifiedRootMove,
                    effectiveCancellation);

                bestMove = depthBestMove;
                bestScore = depthBestScore;
                completedDepth = depth;
                _transpositions.Store(rootKey, Negamax.ScoreToTable(bestScore, 0), new CompactMove(bestMove), depth, TranspositionBound.Exact);
                principalVariation = BuildPrincipalVariation(game, bestMove);
                onDepthCompleted?.Invoke(new SearchResult(completedDepth, negamax.SelectiveDepth, new Score(bestScore), negamax.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, principalVariation));
            }
            catch (OperationCanceledException) when (effectiveCancellation.IsCancellationRequested)
            {
                break;
            }
            catch (Negamax.NodeLimitReachedException)
            {
                break;
            }
        }

        return new SearchResult(completedDepth, negamax.SelectiveDepth, new Score(bestScore), negamax.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, principalVariation);
    }

    private static CancellationTokenSource? CreateTimeLimit(TimeSpan? moveTime)
    {
        if (moveTime is not { } delay || delay == Timeout.InfiniteTimeSpan)
        {
            return null;
        }

        return new CancellationTokenSource(TimeSpan.FromTicks(Math.Clamp(delay.Ticks, 0, MaxTimerDelay.Ticks)));
    }

    private static (Move BestMove, int BestScore) SearchRootWithAspiration(
        Negamax negamax,
        Game game,
        Span<Move> moves,
        int moveCount,
        int depth,
        Move previousBestMove,
        int previousBestScore,
        Move rootTableMove,
        Move diversifiedRootMove,
        CancellationToken cancellationToken)
    {
        const int fullAlpha = int.MinValue + 1;
        const int fullBeta = int.MaxValue;
        var useAspiration = depth > 1 && Math.Abs(previousBestScore) < Score.MateThreshold;
        var window = InitialAspirationWindow;
        var alpha = useAspiration ? Math.Max(fullAlpha, previousBestScore - window) : fullAlpha;
        var beta = useAspiration ? Math.Min(fullBeta, previousBestScore + window) : fullBeta;

        while (true)
        {
            var (bestMove, bestScore) = negamax.SearchRoot(
                game,
                moves,
                moveCount,
                depth,
                previousBestMove,
                rootTableMove,
                diversifiedRootMove,
                alpha,
                beta,
                cancellationToken);

            if (!useAspiration || (bestScore > alpha && bestScore < beta))
            {
                return (bestMove, bestScore);
            }

            if (bestScore <= alpha)
            {
                window = Math.Min(window * 2, MaxAspirationWindow);
                alpha = Math.Max(fullAlpha, previousBestScore - window);
            }
            else
            {
                window = Math.Min(window * 2, MaxAspirationWindow);
                beta = Math.Min(fullBeta, previousBestScore + window);
            }

            if (window == MaxAspirationWindow)
            {
                useAspiration = false;
                alpha = fullAlpha;
                beta = fullBeta;
            }
        }
    }

    private Move[] BuildPrincipalVariation(Game game, Move bestMove)
    {
        if (bestMove == Move.NullMove)
        {
            return [];
        }

        var principalVariation = new List<Move>(Negamax.MaxSearchPly);
        var seenKeys = new HashSet<ulong>();

        game.MakeMove(bestMove);
        principalVariation.Add(bestMove);

        try
        {
            Span<Move> moves = stackalloc Move[218];
            while (!game.IsSearchDraw(principalVariation.Count)
                && principalVariation.Count < Negamax.MaxSearchPly
                && seenKeys.Add(Negamax.GetTranspositionKey(game)))
            {
                var moveCount = game.WriteLegalMoves(moves);
                var key = Negamax.GetTranspositionKey(game);
                if (moveCount == 0 || !_transpositions.TryGet(key, out var entry))
                {
                    break;
                }

                var move = entry.Move.FindMatchingMove(moves, moveCount);
                if (move == Move.NullMove)
                {
                    break;
                }

                game.MakeMove(move);
                principalVariation.Add(move);
            }
        }
        finally
        {
            for (var i = 0; i < principalVariation.Count; i++)
            {
                game.UndoMove();
            }
        }

        return [.. principalVariation];
    }
}
