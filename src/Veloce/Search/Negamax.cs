using System.Diagnostics;
using ChessLite;
using ChessLite.Movement;
using Veloce.Engine;
using Veloce.Evaluation;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed partial class Negamax
{
    private readonly TranspositionTable _transpositions;
    private readonly int _rootMoveOffset;
    private readonly int _depthOffset;
    private readonly CompactMove[] _primaryKillers = new CompactMove[MaxSearchPly];
    private readonly CompactMove[] _secondaryKillers = new CompactMove[MaxSearchPly];
    private readonly int[,,] _history = new int[2, 64, 64];
    private long _nodes;
    private long _nodeLimit = long.MaxValue;
    private int _selectiveDepth;

    internal Negamax(TranspositionTable transpositions, int rootMoveOffset = 0, int depthOffset = 0)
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
        _nodes = 0;
        _nodeLimit = limits.Nodes ?? long.MaxValue;
        _selectiveDepth = 0;
        ResetSearchHeuristics();

        using var timeLimit = limits.MoveTime.HasValue ? new CancellationTokenSource(limits.MoveTime.Value) : null;
        using var linkedCancellation = timeLimit is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeLimit.Token);
        var effectiveCancellation = linkedCancellation?.Token ?? cancellationToken;

        if (IsDraw(game))
        {
            return new SearchResult(0, 0, new Score(0), _nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, []);
        }

        Span<Move> moves = stackalloc Move[218];
        var moveCount = game.WriteLegalMoves(moves);
        if (moveCount == 0)
        {
            return new SearchResult(0, 0, new Score(EvaluateTerminal(game, 0)), _nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, []);
        }

        var bestMove = moves[0];
        var bestScore = MaterialEvaluator.Evaluate(game.Position);
        var completedDepth = 0;
        Move[] principalVariation = [bestMove];
        var rootKey = GetTranspositionKey(game);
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
                _transpositions.Store(rootKey, ScoreToTable(bestScore, 0), new CompactMove(bestMove), depth, TranspositionBound.Exact);
                principalVariation = BuildPrincipalVariation(game, bestMove);
                onDepthCompleted?.Invoke(new SearchResult(completedDepth, _selectiveDepth, new Score(bestScore), _nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, principalVariation));
            }
            catch (OperationCanceledException) when (effectiveCancellation.IsCancellationRequested)
            {
                break;
            }
            catch (NodeLimitReachedException)
            {
                break;
            }
        }

        return new SearchResult(completedDepth, _selectiveDepth, new Score(bestScore), _nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, principalVariation);
    }

    private Move[] BuildPrincipalVariation(Game game, Move bestMove)
    {
        if (bestMove == Move.NullMove)
        {
            return [];
        }

        var principalVariation = new List<Move>(MaxSearchPly);
        var seenKeys = new HashSet<ulong>();

        game.MakeMove(bestMove);
        principalVariation.Add(bestMove);

        try
        {
            Span<Move> moves = stackalloc Move[218];
            while (!IsDraw(game)
                && principalVariation.Count < MaxSearchPly
                && seenKeys.Add(GetTranspositionKey(game)))
            {
                var moveCount = game.WriteLegalMoves(moves);
                var key = GetTranspositionKey(game);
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

    private static bool IsDraw(Game game)
    {
        return game.GetCurrentDrawClaims() != DrawClaim.None || game.GetOutcome() is { IsDraw: true };
    }

    private static ulong GetTranspositionKey(Game game)
    {
        var key = game.Position.ZobristHash ^ ((ulong)game.Position.HalfmoveClock * HalfmoveHashMultiplier);
        return key == 0 ? 1 : key;
    }

    private static int ScoreToTable(int score, int ply)
    {
        if (score > MateThreshold) return score + ply;
        if (score < -MateThreshold) return score - ply;
        return score;
    }

    private static int ScoreFromTable(int score, int ply)
    {
        if (score > MateThreshold) return score - ply;
        if (score < -MateThreshold) return score + ply;
        return score;
    }

}
