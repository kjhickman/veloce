using System.Runtime.CompilerServices;
using ChessLite;
using ChessLite.Movement;
using ChessLite.Primitives;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Search.Transposition;

namespace Veloce.Search;

[SkipLocalsInit]
internal sealed class Negamax
{
    internal const int MaxSearchPly = 128;
    private const int MaxQuiescencePly = 8;
    private const int DeepestEvaluatedPly = MaxSearchPly + MaxQuiescencePly;
    internal const int PlyCapacity = DeepestEvaluatedPly + 1;

    private const int NullMoveMinDepth = 3;
    private const int NullMoveBaseReduction = 3;
    private const int NullMoveDepthDivisor = 4;
    private const int NullMoveEvalMarginDivisor = 200;
    private const int NullMoveMaxEvalMarginReduction = 2;

    private const int ReverseFutilityMaxDepth = 7;
    private const int ReverseFutilityMargin = 80;

    private const int QuietMovePruningMaxDepth = 3;
    private const int LateMovePruningBaseThreshold = 3;
    private const int FutilityMargin = 100;

    private const int SeePruningMaxDepth = 8;
    private const int QuietSeePruningMargin = 64;
    private const int CaptureSeePruningMargin = 20;

    private const int LateMoveReductionMinDepth = 3;
    private const int LateMoveReductionMinSearchedMoves = 2;
    private const int LateMoveReductionTableSize = 64;
    private const int LateMoveReductionHistoryDivisor = 8_192;

    private const int SingularMinDepth = 8;
    private const int SingularTableDepthMargin = 3;
    private const int SingularMarginPerDepth = 2;

    private const int NoTableCutoffHalfmoveClock = 90;

    private const int MaxFailedQuietsTracked = 64;

    private const int InternalIterativeReductionMinDepth = 4;

    private const int TablebaseEntryDepthBonus = 6;

    private const int StaticEvalStackMargin = 8;
    private const int NoStaticEval = int.MinValue;

    private static readonly int[,] LateMoveReductions = CreateLateMoveReductions();

    private readonly TranspositionTable _transpositions;
    private readonly MoveOrderer _ordering;
    private readonly PawnCorrectionHistory _corrections;
    private readonly AccumulatorStack<PlatformKernel> _accumulators;
    private readonly SyzygyProbing? _tablebases;
    private readonly SearchDeadline _deadline;
    private readonly int[] _staticEvals = new int[MaxSearchPly + StaticEvalStackMargin];
    private long _nodes;
    private long _tablebaseHits;
    private long _nextNodeCheck;
    private int _selectiveDepth;

    public Negamax(TranspositionTable transpositions, QuietHistory history, PawnCorrectionHistory corrections, AccumulatorStack<PlatformKernel> accumulators, Game root, SyzygyProbing? tablebases, SearchDeadline deadline)
    {
        _transpositions = transpositions;
        _ordering = new MoveOrderer(history);
        _corrections = corrections;
        _accumulators = accumulators;
        _accumulators.Refresh(root.Position);
        RootEvaluation = Evaluate(root, 0);
        _tablebases = tablebases;
        _deadline = deadline;
    }

    public int RootEvaluation { get; }

    public long Nodes => Volatile.Read(ref _nodes);

    public long TablebaseHits => Volatile.Read(ref _tablebaseHits);

    public int SelectiveDepth => _selectiveDepth;

    internal readonly record struct ProvenRootMove(Move Move, int LowerBound);

    public (Move BestMove, int BestScore) SearchRoot(
        Game game,
        Span<Move> moves,
        int moveCount,
        int depth,
        Move rootTableMove,
        Move diversifiedRootMove,
        int alpha,
        int beta,
        SearchReporter? reporter,
        int moveNumberOffset,
        ref ProvenRootMove? provenBest,
        CancellationToken cancellationToken)
    {
        var depthBestMove = Move.NullMove;
        var depthBestScore = int.MinValue + 1;
        var searchedMoves = 0;
        Span<bool> losingCaptures = stackalloc bool[moveCount];
        StaticExchange.MarkLosingCaptures(game.Position, moves, losingCaptures);
        StoreStaticEval(0, game.IsInCheck() ? NoStaticEval : EvaluateCorrected(game, 0));

        for (var i = 0; i < moveCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var move = _ordering.PickNextRootMove(moves, losingCaptures, moveCount, i, rootTableMove, diversifiedRootMove);
            reporter?.ReportCurrentMove(depth, move, moveNumberOffset + i + 1);
            game.MakeMoveUnchecked(move, out var delta);
            _ordering.SetMoveLeadingTo(1, PieceTo.Of(move));
            var searchedPvWindow = searchedMoves == 0;
            int score;
            try
            {
                _accumulators.Apply(0, delta, game.Position);
                var childDepth = GetChildDepth(depth, game.IsInCheck());
                if (searchedPvWindow)
                {
                    score = -Search(game, childDepth, -beta, -alpha, 1, true, cancellationToken);
                }
                else
                {
                    score = -Search(game, childDepth, -alpha - 1, -alpha, 1, true, cancellationToken);
                    if (score > alpha && score < beta)
                    {
                        score = -Search(game, childDepth, -beta, -alpha, 1, true, cancellationToken);
                        searchedPvWindow = true;
                    }
                }
            }
            finally
            {
                game.UndoMove();
            }

            searchedMoves++;

            if (score > depthBestScore)
            {
                depthBestScore = score;
                depthBestMove = move;
            }

            if (score > alpha)
            {
                alpha = score;
                if (searchedPvWindow && (provenBest is not { } proven || score > proven.LowerBound))
                {
                    provenBest = new ProvenRootMove(move, score);
                }
            }

            if (alpha >= beta)
            {
                break;
            }
        }

        return (depthBestMove, depthBestScore);
    }

    private int Search(Game game, int depth, int alpha, int beta, int ply, bool allowNullMove, CancellationToken cancellationToken, Move excludedMove = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordNode();
        RecordSelectiveDepth(ply);

        if (game.IsSearchDraw(ply))
        {
            return 0;
        }

        if (depth <= 0 || ply >= MaxSearchPly)
        {
            return Quiescence(game, alpha, beta, ply, 0, cancellationToken);
        }

        var isPvNode = (long)beta - alpha > 1;
        alpha = Math.Max(alpha, -Score.Mate + ply);
        beta = Math.Min(beta, Score.Mate - ply - 1);
        if (alpha >= beta)
        {
            return alpha;
        }

        var originalAlpha = alpha;
        var isSingularSearch = excludedMove != Move.NullMove;
        var key = GetTranspositionKey(game);
        if (_transpositions.TryGet(key, out var entry))
        {
            if (!isSingularSearch && entry.Depth >= depth && game.Position.HalfmoveClock < NoTableCutoffHalfmoveClock)
            {
                var score = ScoreFromTable(entry.Score, ply);
                if (entry.Bound == TranspositionBound.Exact)
                {
                    return score;
                }

                if (entry.Bound == TranspositionBound.Lower && score >= beta)
                {
                    return score;
                }

                if (entry.Bound == TranspositionBound.Upper && score <= alpha)
                {
                    return score;
                }
            }
        }

        var bestScore = int.MinValue + 1;
        var maxScore = int.MaxValue;
        if (_tablebases is { } tablebases && !isSingularSearch && tablebases.TryProbe(game.Position, depth, out var wdl))
        {
            _tablebaseHits++;
            var (tablebaseScore, tablebaseBound) = tablebases.ScoreAt(wdl, ply);
            if (tablebaseBound == TranspositionBound.Exact
                || (tablebaseBound == TranspositionBound.Lower ? tablebaseScore >= beta : tablebaseScore <= alpha))
            {
                _transpositions.Store(key, ScoreToTable(tablebaseScore, ply), default, Math.Min(MaxSearchPly - 1, depth + TablebaseEntryDepthBonus), tablebaseBound);
                return tablebaseScore;
            }

            if (isPvNode)
            {
                if (tablebaseBound == TranspositionBound.Lower)
                {
                    bestScore = tablebaseScore;
                    alpha = Math.Max(alpha, tablebaseScore);
                }
                else
                {
                    maxScore = tablebaseScore;
                }
            }
        }

        var inCheck = game.IsInCheck();
        var rawEval = inCheck ? 0 : Evaluate(game, ply);
        int? staticEval = inCheck ? null : _corrections.Correct(game.Position, rawEval);
        StoreStaticEval(ply, staticEval ?? NoStaticEval);
        var improving = staticEval is int currentEval && IsImproving(ply, currentEval);
        var canPrune = !isPvNode && alpha > -Score.DecisiveThreshold && beta < Score.DecisiveThreshold;
        if (canPrune
            && staticEval is int eval
            && depth <= ReverseFutilityMaxDepth
            && eval - ReverseFutilityMargin * (depth - (improving ? 1 : 0)) >= beta)
        {
            return eval;
        }

        if (staticEval is int nullMoveEval && ShouldTryNullMove(game, depth, nullMoveEval, alpha, beta, allowNullMove, isPvNode))
        {
            var nullScore = SearchAfterNullMove(game, depth - 1 - GetNullMoveReduction(depth, nullMoveEval - beta), beta, ply, cancellationToken);
            if (nullScore >= beta)
            {
                return nullScore >= Score.DecisiveThreshold ? beta : nullScore;
            }
        }

        if (!isSingularSearch && depth >= InternalIterativeReductionMinDepth && entry.Move == default)
        {
            depth--;
        }

        Span<Move> moves = stackalloc Move[218];
        var moveCount = game.WriteLegalMoves(moves);
        if (moveCount == 0)
        {
            return EvaluateTerminal(game, ply);
        }

        var tableMove = _transpositions.TryGet(key, out entry)
            ? entry.Move.FindMatchingMove(moves, moveCount)
            : Move.NullMove;

        var extendTableMove = false;
        if (!isSingularSearch
            && depth >= SingularMinDepth
            && tableMove != Move.NullMove
            && entry.Depth >= depth - SingularTableDepthMargin
            && entry.Bound is TranspositionBound.Lower or TranspositionBound.Exact
            && Math.Abs(entry.Score) < Score.DecisiveThreshold)
        {
            var singularBeta = entry.Score - SingularMarginPerDepth * depth;
            var singularScore = Search(game, (depth - 1) / 2, singularBeta - 1, singularBeta, ply, false, cancellationToken, tableMove);
            if (singularScore < singularBeta)
            {
                extendTableMove = true;
            }
            else if (singularBeta >= beta)
            {
                return singularBeta;
            }
        }

        var bestMove = Move.NullMove;
        var searchedMoves = 0;
        var pruneQuietMoves = canPrune && staticEval.HasValue && depth <= QuietMovePruningMaxDepth;
        var pruneLosingExchanges = canPrune && !inCheck && depth <= SeePruningMaxDepth;
        var lateMovePruningThreshold = (LateMovePruningBaseThreshold + depth * depth) / (improving ? 1 : 2);
        Span<Move> failedQuiets = stackalloc Move[MaxFailedQuietsTracked];
        var failedQuietCount = 0;
        Span<bool> losingCaptures = stackalloc bool[moveCount];
        StaticExchange.MarkLosingCaptures(game.Position, moves, losingCaptures);
        Span<int> orderingScores = stackalloc int[moveCount];
        _ordering.ScoreMoves(moves, losingCaptures, orderingScores, tableMove, ply, QuietOrdering.KillersAndHistory);

        for (var i = 0; i < moveCount; i++)
        {
            var move = MoveOrderer.PickNextScoredMove(moves, losingCaptures, orderingScores, i);
            if (move == excludedMove)
            {
                continue;
            }

            if (pruneLosingExchanges
                && searchedMoves > 0
                && move != tableMove
                && !StaticExchange.SeeGe(
                    game.Position,
                    move,
                    move.IsCapture ? -CaptureSeePruningMargin * depth * depth : -QuietSeePruningMargin * depth)
                && !game.Position.GivesCheck(move))
            {
                continue;
            }

            var givesCheck = game.Position.GivesCheck(move);
            if (pruneQuietMoves
                && searchedMoves > 0
                && !move.IsCapture
                && move.PromotedPieceType == PromotedPieceType.None
                && !givesCheck
                && move != tableMove
                && (i >= lateMovePruningThreshold
                    || staticEval.GetValueOrDefault() + FutilityMargin * depth <= alpha))
            {
                continue;
            }

            game.MakeMoveUnchecked(move, out var delta);
            _ordering.SetMoveLeadingTo(ply + 1, PieceTo.Of(move));
            int score;
            try
            {
                _accumulators.Apply(ply, delta, game.Position);
                var childDepth = GetChildDepth(depth, givesCheck || (extendTableMove && move == tableMove));
                if (searchedMoves == 0)
                {
                    score = -Search(game, childDepth, -beta, -alpha, ply + 1, true, cancellationToken);
                }
                else
                {
                    var reduction = GetLateMoveReduction(move, tableMove, depth, searchedMoves, ply, inCheck, givesCheck, alpha, beta, isPvNode, improving);
                    score = -Search(game, childDepth - reduction, -alpha - 1, -alpha, ply + 1, true, cancellationToken);
                    if (reduction > 0 && score > alpha)
                    {
                        score = -Search(game, childDepth, -alpha - 1, -alpha, ply + 1, true, cancellationToken);
                    }

                    if (score > alpha && score < beta)
                    {
                        score = -Search(game, childDepth, -beta, -alpha, ply + 1, true, cancellationToken);
                    }
                }
            }
            finally
            {
                game.UndoMove();
            }

            searchedMoves++;

            if (score > bestScore)
            {
                bestScore = score;
                bestMove = move;
            }

            if (score > alpha)
            {
                alpha = score;
            }

            if (alpha >= beta)
            {
                if (!move.IsCapture)
                {
                    _ordering.RecordQuietCutoff(ply, move, depth, failedQuiets[..failedQuietCount]);
                }

                break;
            }

            if (!move.IsCapture && failedQuietCount < MaxFailedQuietsTracked)
            {
                failedQuiets[failedQuietCount++] = move;
            }
        }

        if (isSingularSearch)
        {
            return bestScore;
        }

        bestScore = Math.Min(bestScore, maxScore);
        var bound = bestScore <= originalAlpha
            ? TranspositionBound.Upper
            : bestScore >= beta
                ? TranspositionBound.Lower
                : TranspositionBound.Exact;
        _transpositions.Store(key, ScoreToTable(bestScore, ply), new CompactMove(bestMove), depth, bound);
        if (!inCheck && !bestMove.IsCapture)
        {
            _corrections.Update(game.Position, depth, rawEval, bestScore, bound);
        }

        return bestScore;
    }

    internal int SearchAfterNullMove(Game game, int depth, int beta, int ply, CancellationToken cancellationToken)
    {
        game.MakeNullMoveUnchecked(out var delta);
        _ordering.SetMoveLeadingTo(ply + 1, PieceTo.None);
        try
        {
            _accumulators.Apply(ply, delta, game.Position);
            return -Search(game, depth, -beta, -beta + 1, ply + 1, false, cancellationToken);
        }
        finally
        {
            game.UndoMove();
        }
    }

    private static bool ShouldTryNullMove(Game game, int depth, int staticEval, int alpha, int beta, bool allowNullMove, bool isPvNode)
    {
        return allowNullMove
            && !isPvNode
            && depth >= NullMoveMinDepth
            && staticEval >= beta
            && alpha > -Score.DecisiveThreshold
            && beta < Score.DecisiveThreshold
            && HasNonPawnMaterial(game);
    }

    private static int GetNullMoveReduction(int depth, int evalMargin)
    {
        return NullMoveBaseReduction
            + depth / NullMoveDepthDivisor
            + Math.Min(evalMargin / NullMoveEvalMarginDivisor, NullMoveMaxEvalMarginReduction);
    }

    private void StoreStaticEval(int ply, int staticEval)
    {
        if (ply < _staticEvals.Length)
        {
            _staticEvals[ply] = staticEval;
        }
    }

    private int StaticEvalAt(int ply) => ply >= 0 && ply < _staticEvals.Length ? _staticEvals[ply] : NoStaticEval;

    private bool IsImproving(int ply, int staticEval)
    {
        var twoPliesUp = StaticEvalAt(ply - 2);
        if (twoPliesUp != NoStaticEval)
        {
            return staticEval > twoPliesUp;
        }

        var fourPliesUp = StaticEvalAt(ply - 4);
        return fourPliesUp == NoStaticEval || staticEval > fourPliesUp;
    }

    private static int GetChildDepth(int depth, bool extended) => extended ? depth : depth - 1;

    private int GetLateMoveReduction(Move move, Move tableMove, int depth, int searchedMoves, int ply, bool inCheck, bool givesCheck, int alpha, int beta, bool isPvNode, bool improving)
    {
        if (depth >= LateMoveReductionMinDepth
            && searchedMoves >= LateMoveReductionMinSearchedMoves
            && !inCheck
            && !givesCheck
            && !move.IsCapture
            && move != tableMove
            && !_ordering.IsKillerMove(ply, move)
            && alpha > -Score.DecisiveThreshold
            && beta < Score.DecisiveThreshold)
        {
            var reduction = LateMoveReductions[Math.Min(depth, LateMoveReductionTableSize - 1), Math.Min(searchedMoves, LateMoveReductionTableSize - 1)]
                - (isPvNode ? 1 : 0)
                + (improving ? 0 : 1)
                - _ordering.QuietHistoryScore(ply, move) / LateMoveReductionHistoryDivisor;
            return Math.Clamp(reduction, 0, depth - 2);
        }

        return 0;
    }

    private static int[,] CreateLateMoveReductions()
    {
        var reductions = new int[LateMoveReductionTableSize, LateMoveReductionTableSize];
        for (var depth = 1; depth < LateMoveReductionTableSize; depth++)
        {
            for (var searchedMoves = 1; searchedMoves < LateMoveReductionTableSize; searchedMoves++)
            {
                reductions[depth, searchedMoves] = (int)(0.75 + Math.Log(depth) * Math.Log(searchedMoves) / 2.25);
            }
        }

        return reductions;
    }

    private static bool HasNonPawnMaterial(Game game)
    {
        var position = game.Position;
        var pieces = position.WhiteToMove
            ? position.WhiteKnights | position.WhiteBishops | position.WhiteRooks | position.WhiteQueens
            : position.BlackKnights | position.BlackBishops | position.BlackRooks | position.BlackQueens;

        return pieces.IsNotEmpty();
    }

    private static bool IsKingAndPawnsSideOutOfMoves(Game game)
    {
        if (HasNonPawnMaterial(game))
        {
            return false;
        }

        Span<Move> moves = stackalloc Move[218];
        return game.WriteLegalMoves(moves) == 0;
    }

    private int Quiescence(Game game, int alpha, int beta, int ply, int qPly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RecordNode();
        RecordSelectiveDepth(ply);

        if (game.IsSearchDraw(ply))
        {
            return 0;
        }

        if (qPly >= MaxQuiescencePly)
        {
            return EvaluateCorrected(game, ply);
        }

        var inCheck = game.IsInCheck();
        if (!inCheck)
        {
            if (IsKingAndPawnsSideOutOfMoves(game))
            {
                return 0;
            }

            var standPat = EvaluateCorrected(game, ply);
            if (standPat >= beta)
            {
                return beta;
            }

            if (standPat > alpha)
            {
                alpha = standPat;
            }
        }

        Span<Move> moves = stackalloc Move[218];
        var moveCount = inCheck ? game.WriteLegalMoves(moves) : game.WriteLegalCaptures(moves);
        if (moveCount == 0)
        {
            return inCheck ? EvaluateTerminal(game, ply) : alpha;
        }

        Span<bool> losingCaptures = stackalloc bool[moveCount];
        StaticExchange.MarkLosingCaptures(game.Position, moves, losingCaptures);
        Span<int> orderingScores = stackalloc int[moveCount];
        _ordering.ScoreMoves(moves, losingCaptures, orderingScores, Move.NullMove, ply, QuietOrdering.None);

        for (var i = 0; i < moveCount; i++)
        {
            var move = MoveOrderer.PickNextScoredMove(moves, losingCaptures, orderingScores, i);
            if (!inCheck && losingCaptures[i])
            {
                continue;
            }

            game.MakeMoveUnchecked(move, out var delta);
            int score;
            try
            {
                _accumulators.Apply(ply, delta, game.Position);
                score = -Quiescence(game, -beta, -alpha, ply + 1, qPly + 1, cancellationToken);
            }
            finally
            {
                game.UndoMove();
            }

            if (score > alpha)
            {
                alpha = score;
            }

            if (alpha >= beta)
            {
                break;
            }
        }

        return alpha;
    }

    public static int EvaluateTerminal(Game game, int ply)
    {
        return game.IsInCheck() ? -Score.Mate + ply : 0;
    }

    private int Evaluate(Game game, int ply) => _accumulators.Evaluate(ply, game.Position);

    private int EvaluateCorrected(Game game, int ply) => _corrections.Correct(game.Position, Evaluate(game, ply));

    private void RecordNode()
    {
        _nodes++;
        if (_nodes >= _nextNodeCheck)
        {
            _nextNodeCheck = _deadline.NextNodeCheck(_nodes);
        }
    }

    private void RecordSelectiveDepth(int ply)
    {
        if (ply > _selectiveDepth)
        {
            _selectiveDepth = ply;
        }
    }

    public static ulong GetTranspositionKey(Game game)
    {
        var key = game.Position.ZobristHash;
        return key == 0 ? 1 : key;
    }

    public static int ScoreToTable(int score, int ply)
    {
        if (score > Score.DecisiveThreshold) return score + ply;
        if (score < -Score.DecisiveThreshold) return score - ply;
        return score;
    }

    private static int ScoreFromTable(int score, int ply)
    {
        if (score > Score.DecisiveThreshold) return score - ply;
        if (score < -Score.DecisiveThreshold) return score + ply;
        return score;
    }
}
