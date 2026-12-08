using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.Primitives;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;

namespace Veloce.UnitTests;

public class AccumulatorStackTests
{
    private const int TreeDepth = 3;
    private const int Capacity = TreeDepth + 1;

    private const string EveryDeltaShapeRoot = "r3k2r/Pppp1ppp/1b3nbN/nP6/BBP1P3/q4N2/Pp1P2PP/R2Q1RK1 w kq - 0 1";

    private static readonly string[] TreeRoots =
    [
        "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1",
        EveryDeltaShapeRoot,
        "rnbq1k1r/pp1Pbppp/2p5/8/2B5/8/PPP1NnPP/RNBQK2R w KQ - 1 8",
    ];

    private static readonly Network RandomNetwork = TestNetworks.Random(seed: 20_261_207);

    [Test]
    public async Task VectorKernels_OnBenchAndPerftPositions_MatchScalar()
    {
        await Assert.That(FirstMismatchWithScalar<Vector128Kernel>()).IsNull();
        await Assert.That(FirstMismatchWithScalar<Vector256Kernel>()).IsNull();
        await Assert.That(FirstMismatchWithScalar<Vector512Kernel>()).IsNull();
        await Assert.That(FirstMismatchWithScalar<PlatformKernel>()).IsNull();
    }

    [Test]
    public async Task Apply_AtEveryNodeOfPerftTrees_MatchesRefresh()
    {
        var incremental = new AccumulatorStack<PlatformKernel>(RandomNetwork, Capacity);
        var refreshed = new AccumulatorStack<PlatformKernel>(RandomNetwork, 1);
        var moveKinds = new HashSet<string>(StringComparer.Ordinal);
        string? firstMismatch = null;
        foreach (var fen in TreeRoots)
        {
            var game = new Game(Fen.Parse(fen));
            incremental.Refresh(game.Position);
            WalkTree(game, TreeDepth, 0, (ply, delta, kind) =>
            {
                moveKinds.Add(kind);
                incremental.Apply(ply, delta);
                refreshed.Refresh(game.Position);
                if (firstMismatch is null && !AreEqual(incremental[ply + 1], refreshed[0]))
                {
                    firstMismatch = $"{kind} into {Fen.Format(game)}";
                }
            });
        }

        await Assert.That(firstMismatch).IsNull();
        await Assert.That(moveKinds.Order(StringComparer.Ordinal)).IsEquivalentTo(
        [
            "capture",
            "capture promotion",
            "en passant",
            "long castle",
            "null move",
            "promotion",
            "quiet",
            "short castle",
        ]);
    }

    [Test]
    public async Task Evaluate_WhenColorsAreMirrored_ReturnsSameScore()
    {
        var original = new AccumulatorStack<PlatformKernel>(RandomNetwork, 1);
        var mirrored = new AccumulatorStack<PlatformKernel>(RandomNetwork, 1);
        var scores = new List<int>();
        string? firstAsymmetric = null;
        foreach (var fen in BenchPositions.Fens)
        {
            var position = Fen.Parse(fen);
            var mirror = Fen.Parse(MirroredFen.Of(fen));
            original.Refresh(position);
            mirrored.Refresh(mirror);
            var score = original.Evaluate(0, position.WhiteToMove);
            scores.Add(score);
            if (firstAsymmetric is null && score != mirrored.Evaluate(0, mirror.WhiteToMove))
            {
                firstAsymmetric = fen;
            }
        }

        await Assert.That(firstAsymmetric).IsNull();
        await Assert.That(scores.Distinct().Count()).IsGreaterThan(1);
    }

    [Test]
    [Arguments("4k3/8/8/8/8/8/8/Q3K3 w - - 0 1", 523_240)]
    [Arguments("4k3/8/8/8/8/8/8/Q3K3 b - - 0 1", -260_120)]
    public async Task Evaluate_WithHandComputedNetwork_FollowsBulletOutputFormula(string fen, int expectedBeforeEvalScale)
    {
        const int sideFeatureValues = Network.InputCount / 2 * Network.HiddenSize;
        var values = new short[Network.FileLength / sizeof(short)];
        values.AsSpan(0, sideFeatureValues).Fill(300);
        values.AsSpan(sideFeatureValues, sideFeatureValues).Fill(-200);
        values.AsSpan(TestNetworks.OutputWeightsStart, Network.HiddenSize).Fill(8);
        values.AsSpan(TestNetworks.OutputWeightsStart + Network.HiddenSize, Network.HiddenSize).Fill(-4);
        values[TestNetworks.OutputBiasIndex] = 1000;
        var stack = new AccumulatorStack<PlatformKernel>(TestNetworks.Load(values), 1);
        var position = Fen.Parse(fen);

        stack.Refresh(position);

        await Assert.That(stack.Evaluate(0, position.WhiteToMove))
            .IsEqualTo(expectedBeforeEvalScale * Network.EvalScale / (Network.QA * Network.QB));
    }

    [Test]
    public async Task Evaluate_WhenOutputSumExceedsInt_KeepsItsSign()
    {
        var stack = new AccumulatorStack<PlatformKernel>(Network.Load(new MemoryStream(TestNetworks.SaturatedFile(65))), 1);
        var position = Fen.Parse("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1");

        stack.Refresh(position);

        await Assert.That(stack.Evaluate(0, position.WhiteToMove)).IsEqualTo(8_486_400 * Network.EvalScale / (Network.QA * Network.QB));
    }

    private static string? FirstMismatchWithScalar<TKernel>()
        where TKernel : IKernel
    {
        var candidate = new AccumulatorStack<TKernel>(RandomNetwork, Capacity);
        var scalar = new AccumulatorStack<ScalarKernel>(RandomNetwork, Capacity);
        string? firstMismatch = null;

        void Compare(Game game, int ply)
        {
            if (firstMismatch is null && !MatchesScalar(candidate, scalar, ply, game.Position.WhiteToMove))
            {
                firstMismatch = $"{typeof(TKernel).Name} at {Fen.Format(game)}";
            }
        }

        foreach (var fen in BenchPositions.Fens)
        {
            var game = new Game(Fen.Parse(fen));
            candidate.Refresh(game.Position);
            scalar.Refresh(game.Position);
            Compare(game, 0);
        }

        var tree = new Game(Fen.Parse(EveryDeltaShapeRoot));
        candidate.Refresh(tree.Position);
        scalar.Refresh(tree.Position);
        WalkTree(tree, TreeDepth, 0, (ply, delta, _) =>
        {
            candidate.Apply(ply, delta);
            scalar.Apply(ply, delta);
            Compare(tree, ply + 1);
        });

        return firstMismatch;
    }

    private static bool MatchesScalar<TKernel>(
        AccumulatorStack<TKernel> candidate,
        AccumulatorStack<ScalarKernel> scalar,
        int ply,
        bool whiteToMove)
        where TKernel : IKernel
    {
        ref readonly var expected = ref scalar[ply];
        return AreEqual(candidate[ply], expected)
            && TKernel.ScreluDot(expected.White, RandomNetwork.UsOutputWeights) == ScalarKernel.ScreluDot(expected.White, RandomNetwork.UsOutputWeights)
            && TKernel.ScreluDot(expected.Black, RandomNetwork.ThemOutputWeights) == ScalarKernel.ScreluDot(expected.Black, RandomNetwork.ThemOutputWeights)
            && candidate.Evaluate(ply, whiteToMove) == scalar.Evaluate(ply, whiteToMove);
    }

    private static void WalkTree(Game game, int depth, int ply, Action<int, MoveDelta, string> visit)
    {
        if (!game.IsInCheck())
        {
            game.MakeNullMoveUnchecked(out var nullDelta);
            visit(ply, nullDelta, "null move");
            game.UndoMove();
        }

        Span<Move> moves = stackalloc Move[218];
        var moveCount = game.WriteLegalMoves(moves);
        for (var i = 0; i < moveCount; i++)
        {
            game.MakeMoveUnchecked(moves[i], out var delta);
            visit(ply, delta, Kind(moves[i]));
            if (depth > 1)
            {
                WalkTree(game, depth - 1, ply + 1, visit);
            }

            game.UndoMove();
        }
    }

    private static string Kind(Move move) => move switch
    {
        { SpecialMoveType: SpecialMoveType.ShortCastle } => "short castle",
        { SpecialMoveType: SpecialMoveType.LongCastle } => "long castle",
        { SpecialMoveType: SpecialMoveType.EnPassant } => "en passant",
        { PromotedPieceType: not PromotedPieceType.None, IsCapture: true } => "capture promotion",
        { PromotedPieceType: not PromotedPieceType.None } => "promotion",
        { IsCapture: true } => "capture",
        _ => "quiet",
    };

    private static bool AreEqual(in Accumulator left, in Accumulator right) =>
        ((ReadOnlySpan<short>)left.White).SequenceEqual(right.White)
        && ((ReadOnlySpan<short>)left.Black).SequenceEqual(right.Black);
}
