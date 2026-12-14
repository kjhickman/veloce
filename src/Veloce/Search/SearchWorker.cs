using System.Diagnostics;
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
            var rootTableMove = transpositions.TryGet(rootKey, out var rootEntry)
                ? rootMoves.Find(rootEntry.Move)
                : Move.NullMove;
            var root = new RootSearch(rootMoves, depth, lines, rootTableMove);
            try
            {
                while (!root.IsComplete)
                {
                    var line = root.NextLine();
                    var (lineMove, lineScore) = SearchRootWithAspiration(negamax, game, line, reporter);

                    if (line.Index == 0)
                    {
                        completedDepth = depth;
                        if (rootMoves.CoversEveryLegalMove)
                        {
                            transpositions.Store(rootKey, Negamax.ScoreToTable(lineScore, 0), new CompactMove(lineMove), depth, TranspositionBound.Exact);
                        }
                    }

                    root.Complete(new SearchLine(new Score(lineScore), PrincipalVariation.Build(transpositions, game, lineMove)));
                }

                lines = tablebases.SortedBestFirst(root.Lines);
                reporter?.ReportDepthCompleted(completedDepth, lines);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (root.Lines.Count > 0)
                {
                    lines = tablebases.SortedBestFirst(root.Lines);
                }
                else if (root.ProvenBest is { } proven)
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
        in RootSearch.Line line,
        SearchReporter? reporter)
    {
        const int fullAlpha = int.MinValue + 1;
        const int fullBeta = int.MaxValue;
        var depth = line.Depth;
        var previousBestScore = line.Previous?.Score.Value ?? negamax.RootEvaluation;
        var useAspiration = depth > 1 && Math.Abs(previousBestScore) < Score.DecisiveThreshold;
        var window = InitialAspirationWindow;
        var alpha = useAspiration ? Math.Max(fullAlpha, previousBestScore - window) : fullAlpha;
        var beta = useAspiration ? Math.Min(fullBeta, previousBestScore + window) : fullBeta;
        var boundReporter = line.Index == 0 ? reporter : null;

        while (true)
        {
            var (bestMove, bestScore) = negamax.SearchRoot(line, alpha, beta, reporter);

            if (!useAspiration || (bestScore > alpha && bestScore < beta))
            {
                return (bestMove, bestScore);
            }

            if (bestScore <= alpha)
            {
                boundReporter?.ReportFailLow(depth, bestScore, line.Previous?.PrincipalVariation ?? []);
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
