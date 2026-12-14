using System.Diagnostics;
using System.Runtime.InteropServices;
using ChessLite;
using ChessLite.Movement;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class SearchWorker(TranspositionTable transpositions, int threadNumber)
{
    private const int InitialAspirationWindow = 25;
    private const int MaxAspirationWindow = Score.Mate * 2;

    private readonly PawnCorrectionHistory _corrections = new();
    private AccumulatorStack<PlatformKernel>? _accumulators;

    public QuietHistory History { get; } = new();

    private bool IsMain => threadNumber == 0;

    public void ClearHistory()
    {
        History.Clear();
        _corrections.Clear();
    }

    public Negamax BeginSearch(Game game, Network network, SearchTablebases tablebases, SearchDeadline deadline)
    {
        var negamax = new Negamax(transpositions, History, _corrections, AccumulatorsFor(network), game, tablebases.InSearch, deadline);
        deadline.Join(negamax);
        return negamax;
    }

    public SearchResult FindBestMove(Game game, Network network, SearchLimits limits, SearchTablebases tablebases, SearchDeadline deadline, SearchReporting? reporting)
    {
        var now = Stopwatch.GetTimestamp();
        var negamax = BeginSearch(game, network, tablebases, deadline);
        var token = deadline.Token;

        if (RootMoves.Generate(game, limits, tablebases, threadNumber) is not { } rootMoves)
        {
            return new SearchResult(0, 0, deadline.Nodes, Stopwatch.GetElapsedTime(now), transpositions.HashFull, [new SearchLine(new Score(Negamax.EvaluateTerminal(game, 0)), [])]) { TablebaseHits = deadline.TablebaseHits };
        }

        using var reporter = reporting is null ? null : new SearchReporter(reporting, transpositions, negamax, tablebases, deadline);

        SearchLine[] lines = [new SearchLine(new Score(negamax.RootEvaluation), [rootMoves.FallbackMove])];
        var completedDepth = 0;
        var rootKey = Negamax.GetTranspositionKey(game);

        var maxDepth = MaxDepth(limits, rootMoves.LegalCount);
        var startDepth = Math.Min(maxDepth, 1 + threadNumber);
        for (var depth = startDepth; depth <= maxDepth && ShouldStartDepth(depth, startDepth, lines[0].Score, limits, now); depth++)
        {
            Negamax.ProvenRootMove? provenBest = null;
            var depthLines = new List<SearchLine>(rootMoves.LineCount);
            try
            {
                var rootTableMove = transpositions.TryGet(rootKey, out var rootEntry)
                    ? rootMoves.Find(rootEntry.Move)
                    : Move.NullMove;
                while (depthLines.Count < rootMoves.LineCount)
                {
                    var line = depthLines.Count;
                    var lineMoves = rootMoves.CandidatesAfter(CollectionsMarshal.AsSpan(depthLines));
                    var lineTableMove = line == 0 ? rootTableMove : FirstMoveAmong(lines, lineMoves);
                    var previousLine = line < lines.Length ? lines[line] : null;
                    var (lineMove, lineScore) = SearchRootWithAspiration(
                        negamax,
                        game,
                        lineMoves,
                        depth,
                        previousLine?.Score.Value ?? negamax.RootEvaluation,
                        previousLine?.PrincipalVariation ?? [],
                        lineTableMove,
                        rootMoves.DiversifiedMove,
                        line,
                        reporter,
                        ref provenBest);

                    if (line == 0)
                    {
                        completedDepth = depth;
                        if (rootMoves.CoversEveryLegalMove)
                        {
                            transpositions.Store(rootKey, Negamax.ScoreToTable(lineScore, 0), new CompactMove(lineMove), depth, TranspositionBound.Exact);
                        }
                    }

                    depthLines.Add(new SearchLine(new Score(lineScore), PrincipalVariation.Build(transpositions, game, lineMove)));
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
                    lines = [new SearchLine(new Score(proven.LowerBound, ScoreBound.Lower), PrincipalVariation.Build(transpositions, game, proven.Move))];
                }

                break;
            }
        }

        return new SearchResult(completedDepth, negamax.SelectiveDepth, deadline.Nodes, Stopwatch.GetElapsedTime(now), transpositions.HashFull, tablebases.Reported(lines)) { TablebaseHits = deadline.TablebaseHits };
    }

    private AccumulatorStack<PlatformKernel> AccumulatorsFor(Network network)
    {
        if (_accumulators is null || !ReferenceEquals(_accumulators.Network, network))
        {
            _accumulators = new AccumulatorStack<PlatformKernel>(network, Negamax.PlyCapacity);
        }

        return _accumulators;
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

    private static int MaxDepth(SearchLimits limits, int legalMoveCount) =>
        limits.Time is TimeBudget.Clock && legalMoveCount == 1
            ? 1
            : Math.Clamp(limits.Depth ?? Negamax.MaxSearchPly, 1, Negamax.MaxSearchPly);

    private bool ShouldStartDepth(int depth, int startDepth, Score bestScore, SearchLimits limits, long searchStart) =>
        depth == startDepth
        || (!FoundMateWithin(bestScore, limits.Mate)
            && (!IsMain
                || limits.Time is not TimeBudget.Clock clock
                || Stopwatch.GetElapsedTime(searchStart).Ticks < clock.Soft.Ticks));

    private static bool FoundMateWithin(Score score, int? mate) =>
        mate is { } limit && score.MateIn is int moves && moves > 0 && moves <= limit;

    private static (Move BestMove, int BestScore) SearchRootWithAspiration(
        Negamax negamax,
        Game game,
        Span<Move> moves,
        int depth,
        int previousBestScore,
        Move[] previousPrincipalVariation,
        Move rootTableMove,
        Move diversifiedRootMove,
        int line,
        SearchReporter? reporter,
        ref Negamax.ProvenRootMove? provenBest)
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
                moves,
                depth,
                rootTableMove,
                diversifiedRootMove,
                alpha,
                beta,
                reporter,
                line,
                ref provenBest);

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
}
