using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.Primitives;
using ChessLite.State;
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
        "8/5p2/4k3/8/8/4K3/2P5/8 w - - 0 1",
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
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(32)]
    public async Task UpdateRows_WithOverflowingRows_MatchesFromScratch(int rowCount)
    {
        var bias = new HiddenLayer();
        var weights = new HiddenLayer[64];
        var removed = Enumerable.Range(0, rowCount).ToArray();
        var added = Enumerable.Range(32, rowCount).ToArray();
        for (var i = 0; i < Network.HiddenSize; i++)
        {
            var sign = (i & 1) == 0 ? 1 : -1;
            bias[i] = (short)(sign * short.MaxValue);
            for (var row = 0; row < weights.Length; row++)
            {
                weights[row][i] = (short)(sign * (2_000 + row + i));
            }
        }

        await Assert.That(UpdateMatchesFromScratch<ScalarKernel>(bias, weights, removed, added)).IsTrue();
        await Assert.That(UpdateMatchesFromScratch<Vector128Kernel>(bias, weights, removed, added)).IsTrue();
        await Assert.That(UpdateMatchesFromScratch<Vector256Kernel>(bias, weights, removed, added)).IsTrue();
        await Assert.That(UpdateMatchesFromScratch<Vector512Kernel>(bias, weights, removed, added)).IsTrue();
        await Assert.That(UpdateMatchesFromScratch<PlatformKernel>(bias, weights, removed, added)).IsTrue();
    }

    [Test]
    [Arguments((short)127)]
    [Arguments((short)-127)]
    [Arguments(Network.MaxOutputWeight)]
    [Arguments((short)-Network.MaxOutputWeight)]
    public async Task ScreluDot_WithSaturatedNeurons_ReturnsFullSum(short weight)
    {
        var hidden = new short[Network.HiddenSize];
        var weights = new short[Network.HiddenSize];
        Array.Fill(hidden, (short)Network.QA);
        Array.Fill(weights, weight);
        var expected = (long)Network.HiddenSize * Network.QA * Network.QA * weight;

        long[] dots =
        [
            ScalarKernel.ScreluDot(hidden, weights),
            Vector128Kernel.ScreluDot(hidden, weights),
            Vector256Kernel.ScreluDot(hidden, weights),
            Vector512Kernel.ScreluDot(hidden, weights),
            PlatformKernel.ScreluDot(hidden, weights),
        ];
        await Assert.That(dots).IsEquivalentTo(Enumerable.Repeat(expected, dots.Length));
    }

    [Test]
    public async Task ScreluDot_WithNetworkHiddenSize_FitsInVector128IntLane()
    {
        var productsPerIntLane = (long)Network.HiddenSize / Vector128<int>.Count;
        var maxLaneSum = productsPerIntLane * Network.QA * Network.QA * Network.MaxOutputWeight;

        await Assert.That(maxLaneSum).IsLessThanOrEqualTo(int.MaxValue);
    }

    [Test]
    public async Task Apply_AtEveryNodeOfPerftTrees_MatchesFromScratch()
    {
        var incremental = new AccumulatorStack<PlatformKernel>(RandomNetwork, Capacity);
        var moveKinds = new HashSet<string>(StringComparer.Ordinal);
        string? firstMismatch = null;
        foreach (var fen in TreeRoots)
        {
            var game = new Game(Fen.Parse(fen));
            incremental.Refresh(game.Position);
            WalkTree(game, TreeDepth, 0, (ply, delta, kind) =>
            {
                moveKinds.Add(kind);
                incremental.Apply(ply, delta, game.Position);
                if (firstMismatch is null && !AreEqual(incremental[ply + 1], FromScratch(game.Position)))
                {
                    firstMismatch = $"{kind} into {Fen.Format(game)}";
                }
            });
        }

        await Assert.That(firstMismatch).IsNull();
        await Assert.That(moveKinds.Order(StringComparer.Ordinal)).IsEquivalentTo(
        [
            "black king changes frame",
            "black long castle",
            "black short castle",
            "capture",
            "capture promotion",
            "en passant",
            "null move",
            "promotion",
            "quiet",
            "white king changes frame",
            "white long castle",
            "white short castle",
        ]);
    }

    [Test]
    [Arguments("4k3/8/8/8/8/8/8/4K3 w - - 0 1", "e1d1 e8d8 d1e1 d8e8 e1d2 e8e7 d2e3")]
    [Arguments("4k3/8/8/8/8/8/8/4K3 w - - 0 1", "e1f1")]
    [Arguments("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1", "e1c1")]
    [Arguments("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1", "e1g1")]
    [Arguments("r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1", "e8c8")]
    [Arguments("4k3/8/8/8/8/8/3p4/4K3 w - - 0 1", "e1d2")]
    [Arguments("4k3/8/8/8/8/8/4p3/3K4 w - - 0 1", "d1e2")]
    [Arguments("1k6/8/8/8/8/8/8/1K6 w - - 0 1", "b1b2 b8b7 b2b3 b7b6")]
    public async Task Apply_AfterKingMoves_MatchesFromScratch(string fen, string line)
    {
        var moves = line.Split(' ');
        var game = new Game(Fen.Parse(fen));
        var incremental = new AccumulatorStack<PlatformKernel>(RandomNetwork, moves.Length + 1);
        incremental.Refresh(game.Position);
        for (var ply = 0; ply < moves.Length; ply++)
        {
            incremental.Apply(ply, MakeMove(game, moves[ply]), game.Position);
            await Assert.That(AreEqual(incremental[ply + 1], FromScratch(game.Position))).IsTrue();
        }
    }

    [Test]
    public async Task Apply_AfterKingCrossingAndNullMove_MatchesFromScratchOnSibling()
    {
        var game = new Game(Fen.Parse("4k3/8/8/8/8/8/8/4K3 w - - 0 1"));
        var incremental = new AccumulatorStack<PlatformKernel>(RandomNetwork, 3);
        incremental.Refresh(game.Position);
        incremental.Apply(0, MakeMove(game, "e1d1"), game.Position);

        game.MakeNullMoveUnchecked();
        incremental.Apply(1, MoveDelta.Empty, game.Position);
        await Assert.That(AreEqual(incremental[2], FromScratch(game.Position))).IsTrue();

        game.UndoMove();
        incremental.Apply(1, MakeMove(game, "e8d8"), game.Position);
        await Assert.That(AreEqual(incremental[2], FromScratch(game.Position))).IsTrue();
    }

    [Test]
    public async Task Refresh_WhenReusingSlotsAfterCapturePromotions_MatchesFromScratch()
    {
        var stack = new AccumulatorStack<PlatformKernel>(RandomNetwork, 1);
        var full = Fen.Parse("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1");
        var game = new Game(Fen.Parse("1r2k3/P7/8/8/8/8/7p/4K1R1 w - - 0 1"));

        stack.Refresh(full);
        stack.Refresh(game.Position);
        await Assert.That(AreEqual(stack[0], FromScratch(game.Position))).IsTrue();

        game.MakeUciMove("a7b8n");
        game.MakeUciMove("h2g1n");
        stack.Refresh(game.Position);
        await Assert.That(AreEqual(stack[0], FromScratch(game.Position))).IsTrue();

        stack.Refresh(full);
        await Assert.That(AreEqual(stack[0], FromScratch(full))).IsTrue();
    }

    [Test]
    public async Task Refresh_WhenFilesAreMirrored_BuildsIdenticalAccumulators()
    {
        var original = new AccumulatorStack<PlatformKernel>(RandomNetwork, 1);
        var mirrored = new AccumulatorStack<PlatformKernel>(RandomNetwork, 1);
        foreach (var fen in BenchPositions.Fens)
        {
            var fields = fen.Split(' ');
            fields[0] = string.Join('/', fields[0].Split('/').Select(rank => new string(rank.Reverse().ToArray())));
            fields[2] = "-";
            if (fields[3] != "-")
            {
                fields[3] = $"{(char)('h' - (fields[3][0] - 'a'))}{fields[3][1]}";
            }

            original.Refresh(Fen.Parse(fen));
            mirrored.Refresh(Fen.Parse(string.Join(' ', fields)));
            await Assert.That(AreEqual(original[0], mirrored[0])).IsTrue();
        }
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
            var score = original.Evaluate(0, position);
            scores.Add(score);
            if (firstAsymmetric is null && score != mirrored.Evaluate(0, mirror))
            {
                firstAsymmetric = fen;
            }
        }

        await Assert.That(firstAsymmetric).IsNull();
        await Assert.That(scores.Distinct().Count()).IsGreaterThan(1);
    }

    [Test]
    [Arguments("4k3/8/8/8/8/8/8/Q3K3 w - - 0 1", 8)]
    [Arguments("4k3/8/8/8/8/8/8/Q3K3 b - - 0 1", -4)]
    public async Task Evaluate_WithHandComputedNetwork_FollowsBulletOutputFormula(string fen, int activeOutputWeight)
    {
        const int sideFeatureValues = FeatureTable.Chess768Count / 2 * Network.HiddenSize;
        var values = new short[Network.FileLength / sizeof(short)];
        for (var start = 0; start < TestNetworks.OutputWeightsStart - Network.HiddenSize; start += 2 * sideFeatureValues)
        {
            values.AsSpan(start, sideFeatureValues).Fill(300);
            values.AsSpan(start + sideFeatureValues, sideFeatureValues).Fill(-200);
        }
        values.AsSpan(TestNetworks.OutputWeightsStart, Network.HiddenSize).Fill(8);
        values.AsSpan(TestNetworks.OutputWeightsStart + Network.HiddenSize, Network.HiddenSize).Fill(-4);
        values[TestNetworks.OutputBiasStart] = 1000;
        var stack = new AccumulatorStack<PlatformKernel>(TestNetworks.Load(values), 1);
        var position = Fen.Parse(fen);

        stack.Refresh(position);

        var expectedBeforeEvalScale = Network.QA * Network.HiddenSize * activeOutputWeight + 1000;
        await Assert.That(stack.Evaluate(0, position))
            .IsEqualTo(expectedBeforeEvalScale * Network.EvalScale / (Network.QA * Network.QB));
    }

    [Test]
    public async Task Evaluate_WithSameAccumulator_SelectsFirstAndLastOutputBucketsByPieceCount()
    {
        var values = new short[Network.FileLength / sizeof(short)];
        values[Network.InputCount * Network.HiddenSize] = Network.QA;
        values[TestNetworks.OutputWeightsStart] = Network.QB;
        values[TestNetworks.OutputBiasStart - 2 * Network.HiddenSize] = -Network.QB;
        var stack = new AccumulatorStack<PlatformKernel>(TestNetworks.Load(values), 1);
        var twoPieces = Fen.Parse("4k3/8/8/8/8/8/8/4K3 w - - 0 1");
        var thirtyTwoPieces = Fen.Parse("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1");

        stack.Refresh(twoPieces);

        await Assert.That(stack.Evaluate(0, twoPieces)).IsEqualTo(Network.EvalScale);
        await Assert.That(stack.Evaluate(0, thirtyTwoPieces)).IsEqualTo(-Network.EvalScale);
    }

    [Test]
    public async Task Evaluate_WhenOutputSumExceedsInt_KeepsItsSign()
    {
        const short outputWeight = 65;
        var stack = new AccumulatorStack<PlatformKernel>(Network.Load(new MemoryStream(TestNetworks.SaturatedFile(outputWeight))), 1);
        var position = Fen.Parse("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1");

        stack.Refresh(position);

        const int expected = 2 * Network.HiddenSize * outputWeight * Network.EvalScale / Network.QB;
        await Assert.That(stack.Evaluate(0, position)).IsEqualTo(Math.Min(expected, Score.MaxStaticEvaluation));
    }

    private static bool UpdateMatchesFromScratch<TKernel>(in HiddenLayer bias, ReadOnlySpan<HiddenLayer> weights, ReadOnlySpan<int> removed, ReadOnlySpan<int> added)
        where TKernel : IKernel
    {
        var cached = SumRows(bias, weights, removed);
        TKernel.UpdateRows(ref cached, weights, removed, added);
        var expected = SumRows(bias, weights, added);
        return ((ReadOnlySpan<short>)cached).SequenceEqual(expected);
    }

    private static Accumulator FromScratch(Position position)
    {
        var kings = KingBuckets.Of(position);
        var white = FeatureTable.White;
        var black = FeatureTable.Black;
        Span<int> whiteRows = stackalloc int[FeatureTable.SquareCount];
        Span<int> blackRows = stackalloc int[FeatureTable.SquareCount];
        var count = 0;
        for (var pieceType = PieceType.WhitePawn; pieceType <= PieceType.BlackKing; pieceType++)
        {
            var pieces = position.GetPieceBitboard(pieceType);
            while (pieces.IsNotEmpty())
            {
                var index = FeatureTable.Index(pieceType, pieces.GetFirstSquare());
                whiteRows[count] = kings.White.Row(white[index]);
                blackRows[count++] = kings.Black.Row(black[index]);
                pieces &= pieces - 1;
            }
        }

        return new Accumulator
        {
            White = SumRows(RandomNetwork.FeatureBias, RandomNetwork.FeatureWeights, whiteRows[..count]),
            Black = SumRows(RandomNetwork.FeatureBias, RandomNetwork.FeatureWeights, blackRows[..count]),
        };
    }

    private static HiddenLayer SumRows(in HiddenLayer bias, ReadOnlySpan<HiddenLayer> weights, ReadOnlySpan<int> rows)
    {
        var result = bias;
        var sums = MemoryMarshal.Cast<short, Vector<short>>((Span<short>)result);
        foreach (var row in rows)
        {
            var values = MemoryMarshal.Cast<short, Vector<short>>((ReadOnlySpan<short>)weights[row]);
            for (var i = 0; i < sums.Length; i++)
            {
                sums[i] += values[i];
            }
        }

        return result;
    }

    private static string? FirstMismatchWithScalar<TKernel>()
        where TKernel : IKernel
    {
        var candidate = new AccumulatorStack<TKernel>(RandomNetwork, Capacity);
        var scalar = new AccumulatorStack<ScalarKernel>(RandomNetwork, Capacity);
        string? firstMismatch = null;

        void Compare(Game game, int ply)
        {
            if (firstMismatch is null && !MatchesScalar(candidate, scalar, ply, game.Position))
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
            candidate.Apply(ply, delta, tree.Position);
            scalar.Apply(ply, delta, tree.Position);
            Compare(tree, ply + 1);
        });

        return firstMismatch;
    }

    private static bool MatchesScalar<TKernel>(
        AccumulatorStack<TKernel> candidate,
        AccumulatorStack<ScalarKernel> scalar,
        int ply,
        Position position)
        where TKernel : IKernel
    {
        ref readonly var expected = ref scalar[ply];
        ref readonly var bucket = ref RandomNetwork.GetOutputBucket(position.AllPieces.Count());
        return AreEqual(candidate[ply], expected)
            && TKernel.ScreluDot(expected.White, bucket.UsWeights) == ScalarKernel.ScreluDot(expected.White, bucket.UsWeights)
            && TKernel.ScreluDot(expected.Black, bucket.ThemWeights) == ScalarKernel.ScreluDot(expected.Black, bucket.ThemWeights)
            && candidate.Evaluate(ply, position) == scalar.Evaluate(ply, position);
    }

    private static void WalkTree(Game game, int depth, int ply, Action<int, MoveDelta, string> visit)
    {
        if (!game.IsInCheck())
        {
            game.MakeNullMoveUnchecked();
            visit(ply, MoveDelta.Empty, "null move");
            game.UndoMove();
        }

        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        var moveCount = game.WriteLegalMoves(moves);
        for (var i = 0; i < moveCount; i++)
        {
            game.MakeMoveUnchecked(moves[i]);
            visit(ply, MoveDelta.From(moves[i]), Kind(moves[i]));
            if (depth > 1)
            {
                WalkTree(game, depth - 1, ply + 1, visit);
            }

            game.UndoMove();
        }
    }

    private static string Kind(Move move) => move switch
    {
        { SpecialMoveType: SpecialMoveType.ShortCastle } => move.PieceType == PieceType.WhiteKing ? "white short castle" : "black short castle",
        { SpecialMoveType: SpecialMoveType.LongCastle } => move.PieceType == PieceType.WhiteKing ? "white long castle" : "black long castle",
        { PieceType: PieceType.WhiteKing } when CrossesMirror(move) => "white king changes frame",
        { PieceType: PieceType.BlackKing } when CrossesMirror(move) => "black king changes frame",
        { SpecialMoveType: SpecialMoveType.EnPassant } => "en passant",
        { PromotedPieceType: not PromotedPieceType.None, IsCapture: true } => "capture promotion",
        { PromotedPieceType: not PromotedPieceType.None } => "promotion",
        { IsCapture: true } => "capture",
        _ => "quiet",
    };

    private static bool CrossesMirror(Move move) => ((int)move.From % 8 < 4) != ((int)move.To % 8 < 4);

    private static MoveDelta MakeMove(Game game, string uci)
    {
        if (!game.TryParseUciMove(uci, out var move))
        {
            throw new InvalidOperationException($"Could not parse {uci} in {Fen.Format(game)}.");
        }

        game.MakeMoveUnchecked(move);
        return MoveDelta.From(move);
    }

    private static bool AreEqual(in Accumulator left, in Accumulator right) =>
        ((ReadOnlySpan<short>)left.White).SequenceEqual(right.White)
        && ((ReadOnlySpan<short>)left.Black).SequenceEqual(right.Black);
}
