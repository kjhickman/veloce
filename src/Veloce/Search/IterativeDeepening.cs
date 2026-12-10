using System.Diagnostics;
using ChessLite;
using ChessLite.Movement;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class IterativeDeepening
{
    private const int InitialAspirationWindow = 25;
    private const int MaxAspirationWindow = Score.Mate * 2;

    private readonly TranspositionTable _transpositions;
    private readonly QuietHistory _history;
    private readonly PawnCorrectionHistory _corrections;
    private readonly Network _network;
    private readonly int _helperNumber;
    private readonly bool _stopsAtSoftLimit;
    private readonly SearchReporting? _reporting;

    private IterativeDeepening(TranspositionTable transpositions, QuietHistory history, PawnCorrectionHistory corrections, Network network, int helperNumber, bool stopsAtSoftLimit, SearchReporting? reporting)
    {
        _transpositions = transpositions;
        _history = history;
        _corrections = corrections;
        _network = network;
        _helperNumber = helperNumber;
        _stopsAtSoftLimit = stopsAtSoftLimit;
        _reporting = reporting;
    }

    public static IterativeDeepening Main(TranspositionTable transpositions, QuietHistory history, PawnCorrectionHistory corrections, Network network, SearchReporting? reporting) =>
        new(transpositions, history, corrections, network, 0, stopsAtSoftLimit: true, reporting);

    public static IterativeDeepening Helper(TranspositionTable transpositions, QuietHistory history, PawnCorrectionHistory corrections, Network network, int helperNumber) =>
        new(transpositions, history, corrections, network, helperNumber, stopsAtSoftLimit: false, reporting: null);

    public SearchResult FindBestMove(Game game, SearchLimits limits, SearchTablebases tablebases, SearchDeadline deadline)
    {
        var now = Stopwatch.GetTimestamp();
        var negamax = new Negamax(_transpositions, _history, _corrections, _network, game, tablebases.InSearch, deadline);
        var token = deadline.Token;

        Span<Move> moves = stackalloc Move[218];
        var legalMoveCount = game.WriteLegalMoves(moves);
        if (legalMoveCount == 0)
        {
            return new SearchResult(0, 0, deadline.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, [new SearchLine(new Score(Negamax.EvaluateTerminal(game, 0)), [])]) { TablebaseHits = deadline.TablebaseHits };
        }

        using var reporter = _reporting is null ? null : new SearchReporter(_reporting, _transpositions, negamax, tablebases, deadline);

        var moveCount = limits.SearchMoves is { } searchMoves ? RestrictRootMoves(moves[..legalMoveCount], searchMoves) : legalMoveCount;
        tablebases.SortBestFirst(moves[..moveCount]);
        var rootScoreIsExact = moveCount == legalMoveCount;
        var lineCount = Math.Clamp(limits.MultiPv, 1, moveCount);
        SearchLine[] lines = [new SearchLine(new Score(negamax.RootEvaluation), [moves[0]])];
        var completedDepth = 0;
        var rootKey = Negamax.GetTranspositionKey(game);
        var diversifiedRootMove = _helperNumber == 0 ? Move.NullMove : moves[_helperNumber % moveCount];

        var maxDepth = MaxDepth(limits, legalMoveCount);
        var startDepth = Math.Min(maxDepth, 1 + _helperNumber);
        for (var depth = startDepth; depth <= maxDepth && ShouldStartDepth(depth, startDepth, lines[0].Score, limits, now); depth++)
        {
            Negamax.ProvenRootMove? provenBest = null;
            var depthLines = new List<SearchLine>(lineCount);
            try
            {
                var rootTableMove = _transpositions.TryGet(rootKey, out var rootEntry)
                    ? rootEntry.Move.FindMatchingMove(moves, moveCount)
                    : Move.NullMove;
                while (depthLines.Count < lineCount)
                {
                    var line = depthLines.Count;
                    if (line > 0)
                    {
                        MoveToFront(moves[(line - 1)..moveCount], depthLines[line - 1].PrincipalVariation[0]);
                    }

                    var lineMoves = moves[line..];
                    var lineMoveCount = tablebases.BestRankCount(lineMoves[..(moveCount - line)]);
                    var lineTableMove = line == 0 ? rootTableMove : FirstMoveAmong(lines, lineMoves[..lineMoveCount]);
                    var previousLine = line < lines.Length ? lines[line] : null;
                    var (lineMove, lineScore) = SearchRootWithAspiration(
                        negamax,
                        game,
                        lineMoves,
                        lineMoveCount,
                        depth,
                        previousLine?.Score.Value ?? negamax.RootEvaluation,
                        previousLine?.PrincipalVariation ?? [],
                        lineTableMove,
                        diversifiedRootMove,
                        line,
                        reporter,
                        ref provenBest,
                        token);

                    if (line == 0)
                    {
                        completedDepth = depth;
                        if (rootScoreIsExact)
                        {
                            _transpositions.Store(rootKey, Negamax.ScoreToTable(lineScore, 0), new CompactMove(lineMove), depth, TranspositionBound.Exact);
                        }
                    }

                    depthLines.Add(new SearchLine(new Score(lineScore), BuildPrincipalVariation(_transpositions, game, lineMove)));
                }

                lines = tablebases.SortedBestFirst(depthLines);
                reporter?.ReportDepthCompleted(completedDepth, lines);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (depthLines.Count > 0)
                {
                    lines = tablebases.SortedBestFirst(depthLines);
                }
                else if (provenBest is { } proven)
                {
                    lines = [new SearchLine(new Score(proven.LowerBound, ScoreBound.Lower), BuildPrincipalVariation(_transpositions, game, proven.Move))];
                }

                break;
            }
        }

        return new SearchResult(completedDepth, negamax.SelectiveDepth, deadline.Nodes, Stopwatch.GetElapsedTime(now), _transpositions.HashFull, tablebases.Reported(lines)) { TablebaseHits = deadline.TablebaseHits };
    }

    private static void MoveToFront(Span<Move> moves, Move move)
    {
        var index = moves.IndexOf(move);
        (moves[0], moves[index]) = (moves[index], moves[0]);
    }

    private static Move FirstMoveAmong(SearchLine[] lines, ReadOnlySpan<Move> moves)
    {
        foreach (var line in lines)
        {
            if (moves.Contains(line.PrincipalVariation[0]))
            {
                return line.PrincipalVariation[0];
            }
        }

        return Move.NullMove;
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

    private static int MaxDepth(SearchLimits limits, int legalMoveCount) =>
        limits.Time is TimeBudget.Clock && legalMoveCount == 1
            ? 1
            : Math.Clamp(limits.Depth ?? Negamax.MaxSearchPly, 1, Negamax.MaxSearchPly);

    private bool ShouldStartDepth(int depth, int startDepth, Score bestScore, SearchLimits limits, long searchStart) =>
        depth == startDepth
        || (!FoundMateWithin(bestScore, limits.Mate)
            && (!_stopsAtSoftLimit
                || limits.Time is not TimeBudget.Clock clock
                || Stopwatch.GetElapsedTime(searchStart).Ticks < clock.Soft.Ticks));

    private static bool FoundMateWithin(Score score, int? mate) =>
        mate is { } limit && score.MateIn is int moves && moves > 0 && moves <= limit;

    private static (Move BestMove, int BestScore) SearchRootWithAspiration(
        Negamax negamax,
        Game game,
        Span<Move> moves,
        int moveCount,
        int depth,
        int previousBestScore,
        Move[] previousPrincipalVariation,
        Move rootTableMove,
        Move diversifiedRootMove,
        int line,
        SearchReporter? reporter,
        ref Negamax.ProvenRootMove? provenBest,
        CancellationToken cancellationToken)
    {
        const int fullAlpha = int.MinValue + 1;
        const int fullBeta = int.MaxValue;
        var useAspiration = depth > 1 && Math.Abs(previousBestScore) < Score.DecisiveThreshold;
        var window = InitialAspirationWindow;
        var alpha = useAspiration ? Math.Max(fullAlpha, previousBestScore - window) : fullAlpha;
        var beta = useAspiration ? Math.Min(fullBeta, previousBestScore + window) : fullBeta;
        var boundReporter = line == 0 ? reporter : null;

        while (true)
        {
            var (bestMove, bestScore) = negamax.SearchRoot(
                game,
                moves,
                moveCount,
                depth,
                rootTableMove,
                diversifiedRootMove,
                alpha,
                beta,
                reporter,
                line,
                ref provenBest,
                cancellationToken);

            if (!useAspiration || (bestScore > alpha && bestScore < beta))
            {
                return (bestMove, bestScore);
            }

            if (bestScore <= alpha)
            {
                boundReporter?.ReportFailLow(depth, bestScore, previousPrincipalVariation);
                window = Math.Min(window * 2, MaxAspirationWindow);
                alpha = Math.Max(fullAlpha, previousBestScore - window);
            }
            else
            {
                boundReporter?.ReportFailHigh(depth, bestScore, bestMove, game);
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

    internal static Move[] BuildPrincipalVariation(TranspositionTable transpositions, Game game, Move bestMove)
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
                if (moveCount == 0 || !transpositions.TryGet(key, out var entry))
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
