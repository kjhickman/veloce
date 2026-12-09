using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.State;
using Veloce.Engine;
using Veloce.Search;
using Veloce.Search.Transposition;

namespace Veloce.UnitTests;

public class NnueSearchTests
{
    private const int QuietHorizon = 3;
    private const int RandomSeed = 20_261_207;
    private const int MaxPawnCorrection = 32;

    private static readonly byte[] RandomNetworkFile = TestNetworks.RandomFile(RandomSeed);

    [Test]
    [Arguments("6kn/5ppp/8/8/8/8/PPP5/NK6 w - - 0 1")]
    [Arguments("nk6/ppp5/8/8/8/8/5PPP/6KN b - - 0 1")]
    [Arguments("6k1/4pppp/8/8/8/8/PPP5/1K6 w - - 0 1")]
    public async Task FindBestMove_WhenNoCaptureOrCheckIsInReach_ScoresFreshEvaluationOfPrincipalVariationEndWithinPawnCorrection(string fen)
    {
        var root = Fen.Parse(fen);
        var engine = TestNetworks.Engine(RandomNetworkFile);
        engine.SetPosition(root);
        var completed = new List<SearchResult>();

        engine.FindBestMove(new SearchLimits(Depth: QuietHorizon), TestReports.OnDepthCompleted(completed.Add));

        await Assert.That(HasCaptureOrCheckWithin(new Game(root), QuietHorizon)).IsFalse();
        await Assert.That(completed.Select(result => result.Depth)).IsEquivalentTo(Enumerable.Range(1, QuietHorizon));
        foreach (var result in completed)
        {
            var line = result.PrincipalVariation.Select(move => move.ToString()).ToArray();
            await Assert.That(line.Length).IsEqualTo(result.Depth);
            await Assert.That(Math.Abs(result.Score.Value - FreshEvaluationForRootSide(root, line))).IsLessThanOrEqualTo(MaxPawnCorrection);
        }
    }

    [Test]
    public async Task FindBestMove_WhenReplyCaptureGainsEvaluation_ScoresFreshEvaluationAfterCapture()
    {
        var root = Fen.Parse("7k/8/8/3p4/4P3/8/8/K7 w - - 0 1");
        var quietKingMove = TestMoves.Find(new Game(root), "a1a2");
        var engine = TestNetworks.Engine(RandomNetworkFile);
        engine.SetPosition(root);

        var result = engine.FindBestMove(new SearchLimits(Depth: 1, SearchMoves: [quietKingMove]));

        var withoutCapture = FreshEvaluationForRootSide(root, "a1a2");
        var afterOnlyCapture = FreshEvaluationForRootSide(root, "a1a2", "d5e4");
        await Assert.That(afterOnlyCapture).IsLessThan(withoutCapture);
        await Assert.That(result.Score.Value).IsEqualTo(afterOnlyCapture);
    }

    [Test]
    public async Task SearchAfterNullMove_WhenOpponentHasNoCapture_StandsPatOnFreshEvaluationOfPassedPosition()
    {
        var game = new Game(Fen.Parse("6kn/5ppp/8/8/8/8/PPP5/NK6 w - - 0 1"));
        var passed = Fen.Parse("6kn/5ppp/8/8/8/8/PPP5/NK6 b - - 0 1");
        using var deadline = new SearchDeadline(CancellationToken.None);
        var negamax = new Negamax(new TranspositionTable(), new QuietHistory(), new PawnCorrectionHistory(), TestNetworks.Random(RandomSeed), game, deadline);
        var scoreAfterPassing = -FreshEvaluationForRootSide(passed);

        var whenBetaIsReached = negamax.SearchAfterNullMove(game, 0, scoreAfterPassing, 0, CancellationToken.None);
        var whenBetaIsOneAbove = negamax.SearchAfterNullMove(game, 0, scoreAfterPassing + 1, 0, CancellationToken.None);

        await Assert.That(whenBetaIsReached).IsEqualTo(scoreAfterPassing);
        await Assert.That(whenBetaIsOneAbove).IsEqualTo(scoreAfterPassing);
    }

    [Test]
    public async Task SearchAfterNullMove_WhenDepthIsNegative_SearchesQuiescenceLikeDepthZero()
    {
        var game = new Game(Fen.Parse("6kn/5ppp/8/8/8/8/PPP5/NK6 w - - 0 1"));
        var passed = Fen.Parse("6kn/5ppp/8/8/8/8/PPP5/NK6 b - - 0 1");
        var betaFarBelowPassedScore = -FreshEvaluationForRootSide(passed) - 1_000;

        using var deadline = new SearchDeadline(CancellationToken.None);

        var atDepthZero = NewNegamax(game, deadline).SearchAfterNullMove(game, 0, betaFarBelowPassedScore, 0, CancellationToken.None);
        var belowDepthZero = NewNegamax(game, deadline).SearchAfterNullMove(game, -2, betaFarBelowPassedScore, 0, CancellationToken.None);

        await Assert.That(belowDepthZero).IsEqualTo(atDepthZero);
    }

    [Test]
    [Arguments(127)]
    [Arguments(-127)]
    public async Task FindBestMove_WhenNetworkOutputIsSaturated_ReportsCentipawnsNotMate(short outputWeight)
    {
        var engine = TestNetworks.Engine(TestNetworks.SaturatedFile(outputWeight));

        var result = engine.FindBestMove(new SearchLimits(Depth: 3));

        await Assert.That(Math.Abs(engine.Evaluate())).IsGreaterThan(0).And.IsLessThan(Score.MateThreshold);
        await Assert.That(result.Score.MateIn).IsNull();
    }

    [Test]
    public async Task SearchRoot_AcrossDepthsAndAspirationWindows_ChargesEveryNodeToSomeRootMove()
    {
        var game = new Game(Fen.Parse("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1"));
        using var deadline = new SearchDeadline(CancellationToken.None);
        var negamax = NewNegamax(game, deadline);
        var moves = new Move[218];
        var moveCount = game.WriteLegalMoves(moves);
        Negamax.ProvenRootMove? provenBest = null;

        var (_, previousScore) = negamax.SearchRoot(game, moves, moveCount, 1, Move.NullMove, Move.NullMove, int.MinValue + 1, int.MaxValue, null, 0, ref provenBest, CancellationToken.None);
        for (var depth = 2; depth <= 4; depth++)
        {
            negamax.SearchRoot(game, moves, moveCount, depth, Move.NullMove, Move.NullMove, previousScore - 1, previousScore + 1, null, 0, ref provenBest, CancellationToken.None);
            (_, previousScore) = negamax.SearchRoot(game, moves, moveCount, depth, Move.NullMove, Move.NullMove, int.MinValue + 1, int.MaxValue, null, 0, ref provenBest, CancellationToken.None);
        }

        var chargedNodes = moves[..moveCount].Sum(negamax.RootMoveNodes);
        await Assert.That(negamax.Nodes).IsGreaterThan(0);
        await Assert.That(chargedNodes).IsEqualTo(negamax.Nodes);
    }

    private static Negamax NewNegamax(Game game, SearchDeadline deadline) =>
        new(new TranspositionTable(), new QuietHistory(), new PawnCorrectionHistory(), TestNetworks.Random(RandomSeed), game, deadline);

    private static int FreshEvaluationForRootSide(Position root, params string[] line)
    {
        var engine = TestNetworks.Engine(RandomNetworkFile);
        engine.SetPosition(root);
        foreach (var move in line)
        {
            if (!engine.TryMakeUciMove(move))
            {
                throw new InvalidOperationException($"Illegal move: {move}");
            }
        }

        return line.Length % 2 == 0 ? engine.Evaluate() : -engine.Evaluate();
    }

    private static bool HasCaptureOrCheckWithin(Game game, int plies)
    {
        Span<Move> moves = stackalloc Move[218];
        if (game.IsInCheck() || game.WriteLegalCaptures(moves) > 0)
        {
            return true;
        }

        if (plies == 0)
        {
            return false;
        }

        var moveCount = game.WriteLegalMoves(moves);
        for (var i = 0; i < moveCount; i++)
        {
            game.MakeMoveUnchecked(moves[i]);
            var found = HasCaptureOrCheckWithin(game, plies - 1);
            game.UndoMove();
            if (found)
            {
                return true;
            }
        }

        return false;
    }
}
