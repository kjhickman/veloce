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

    private readonly TranspositionTable _transpositions;
    private readonly int _helperNumber;
    private readonly bool _stopsAtSoftLimit;

    private IterativeDeepening(TranspositionTable transpositions, int helperNumber, bool stopsAtSoftLimit)
    {
        _transpositions = transpositions;
        _helperNumber = helperNumber;
        _stopsAtSoftLimit = stopsAtSoftLimit;
    }

    public static IterativeDeepening Main(TranspositionTable transpositions) => new(transpositions, 0, stopsAtSoftLimit: true);

    public static IterativeDeepening Helper(TranspositionTable transpositions, int helperNumber) =>
        new(transpositions, helperNumber, stopsAtSoftLimit: false);

    public SearchResult FindBestMove(
        Game game,
        SearchLimits limits,
        Action<SearchResult>? onDepthCompleted,
        SearchDeadline deadline)
    {
        var now = Stopwatch.GetTimestamp();
        var negamax = new Negamax(_transpositions, limits.Nodes ?? long.MaxValue);
        var token = deadline.Token;

        if (game.IsSearchDraw(0))
        {
            return new SearchResult(0, 0, new Score(0), negamax.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, []);
        }

        Span<Move> moves = stackalloc Move[218];
        var legalMoveCount = game.WriteLegalMoves(moves);
        if (legalMoveCount == 0)
        {
            return new SearchResult(0, 0, new Score(Negamax.EvaluateTerminal(game, 0)), negamax.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, []);
        }

        var moveCount = limits.SearchMoves is { } searchMoves ? RestrictRootMoves(moves[..legalMoveCount], searchMoves) : legalMoveCount;
        var rootScoreIsExact = moveCount == legalMoveCount;
        var bestMove = moves[0];
        var bestScore = MaterialEvaluator.Evaluate(game.Position);
        var completedDepth = 0;
        Move[] principalVariation = [bestMove];
        var rootKey = Negamax.GetTranspositionKey(game);
        var diversifiedRootMove = _helperNumber == 0 ? Move.NullMove : moves[_helperNumber % moveCount];

        var maxDepth = Math.Max(1, limits.Depth ?? int.MaxValue);
        var startDepth = Math.Min(maxDepth, 1 + _helperNumber);
        for (var depth = startDepth; depth <= maxDepth && ShouldStartDepth(depth, startDepth, bestScore, limits.Mate, deadline); depth++)
        {
            Negamax.ProvenRootMove? provenBest = null;
            try
            {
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
                    ref provenBest,
                    token);

                bestMove = depthBestMove;
                bestScore = depthBestScore;
                completedDepth = depth;
                if (rootScoreIsExact)
                {
                    _transpositions.Store(rootKey, Negamax.ScoreToTable(bestScore, 0), new CompactMove(bestMove), depth, TranspositionBound.Exact);
                }

                principalVariation = BuildPrincipalVariation(game, bestMove);
                onDepthCompleted?.Invoke(new SearchResult(completedDepth, negamax.SelectiveDepth, new Score(bestScore), negamax.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, principalVariation));
            }
            catch (Exception ex) when (ex is Negamax.NodeLimitReachedException
                || ex is OperationCanceledException && token.IsCancellationRequested)
            {
                if (provenBest is { } proven)
                {
                    bestMove = proven.Move;
                    bestScore = proven.Score;
                    principalVariation = BuildPrincipalVariation(game, bestMove);
                }

                break;
            }
        }

        return new SearchResult(completedDepth, negamax.SelectiveDepth, new Score(bestScore), negamax.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, principalVariation);
    }

    private static int RestrictRootMoves(Span<Move> moves, IReadOnlyList<Move> searchMoves)
    {
        var keptCount = 0;
        foreach (var move in moves)
        {
            if (searchMoves.Contains(move))
            {
                moves[keptCount++] = move;
            }
        }

        return keptCount == 0 ? moves.Length : keptCount;
    }

    private bool ShouldStartDepth(int depth, int startDepth, int bestScore, int? mate, SearchDeadline deadline) =>
        depth == startDepth || (!FoundMateWithin(bestScore, mate) && (!_stopsAtSoftLimit || deadline.AllowsNewDepth));

    private static bool FoundMateWithin(int score, int? mate) =>
        mate is { } limit && new Score(score).MateIn is int moves && moves > 0 && moves <= limit;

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
        ref Negamax.ProvenRootMove? provenBest,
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
                ref provenBest,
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
