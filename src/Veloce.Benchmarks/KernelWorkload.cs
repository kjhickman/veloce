using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.Primitives;
using ChessLite.State;
using Veloce.Evaluation.Nnue;
using Nnue = Veloce.Evaluation.Nnue;

namespace Veloce.Benchmarks;

internal sealed class KernelWorkload
{
    private const string RootFen = "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";

    private readonly Network _network = Network.Embedded;
    private readonly CacheAlignedArray<Accumulator> _accumulators = new(2);
    private readonly CacheAlignedArray<HiddenLayer> _screluWeights = new(1);
    private readonly CacheAlignedArray<HiddenLayer> _updateLayer = new(1);

    private readonly RowPair _quietRemoved;
    private readonly RowPair _quietAdded;
    private readonly RowPair _captureRemoved0;
    private readonly RowPair _captureRemoved1;
    private readonly RowPair _captureAdded;
    private readonly RowPair _castleRemoved0;
    private readonly RowPair _castleRemoved1;
    private readonly RowPair _castleAdded0;
    private readonly RowPair _castleAdded1;

    public KernelWorkload()
    {
        var position = Fen.Parse(RootFen);
        var stack = new AccumulatorStack<Nnue.ScalarKernel>(_network, 1);
        stack.Refresh(position);
        _accumulators[0] = stack[0];
        _accumulators[1] = stack[0];
        _screluWeights[0] = _network.GetOutputBucket(position.AllPieces.Count()).UsWeights;
        _updateLayer[0] = _network.FeatureBias;

        var kings = KingBuckets.Of(position);
        (_quietRemoved, _quietAdded) = ExtractSingle(position, "e5d3", kings);
        (_captureRemoved0, _captureRemoved1, _captureAdded) = ExtractCapture(position, "f3f6", kings);
        (_castleRemoved0, _castleRemoved1, _castleAdded0, _castleAdded1) = ExtractCastle(position, "e1g1", kings);

        SmallDiffRemoved = [WhiteRow(PieceType.WhiteKnight, Square.e5, kings.White), WhiteRow(PieceType.BlackPawn, Square.c7, kings.White)];
        SmallDiffAdded = [WhiteRow(PieceType.WhiteKnight, Square.d3, kings.White), WhiteRow(PieceType.BlackPawn, Square.c5, kings.White)];
        FullRebuildRemoved = [];
        FullRebuildAdded = CollectWhiteRows(position, kings.White);
    }

    public ReadOnlySpan<HiddenLayer> FeatureWeights => _network.FeatureWeights;

    public ReadOnlySpan<short> Hidden => _accumulators[0].White;

    public ReadOnlySpan<short> ScreluWeights => _screluWeights[0];

    public ref readonly Accumulator Source => ref _accumulators[0];

    public ref Accumulator Target => ref _accumulators[1];

    public ref HiddenLayer Layer => ref _updateLayer[0];

    public FeatureRows QuietRemoved => Rows(_quietRemoved);

    public FeatureRows QuietAdded => Rows(_quietAdded);

    public FeatureRows CaptureRemoved0 => Rows(_captureRemoved0);

    public FeatureRows CaptureRemoved1 => Rows(_captureRemoved1);

    public FeatureRows CaptureAdded => Rows(_captureAdded);

    public FeatureRows CastleRemoved0 => Rows(_castleRemoved0);

    public FeatureRows CastleRemoved1 => Rows(_castleRemoved1);

    public FeatureRows CastleAdded0 => Rows(_castleAdded0);

    public FeatureRows CastleAdded1 => Rows(_castleAdded1);

    public int[] SmallDiffRemoved { get; }

    public int[] SmallDiffAdded { get; }

    public int[] FullRebuildRemoved { get; }

    public int[] FullRebuildAdded { get; }

    private FeatureRows Rows(RowPair pair)
    {
        var weights = _network.FeatureWeights;
        return new FeatureRows(in weights[pair.White], in weights[pair.Black]);
    }

    private static (RowPair Removed, RowPair Added) ExtractSingle(Position position, string uci, KingBuckets kings)
    {
        var (removed, added) = ParseDelta(position, uci);
        return (Pair(removed[0], kings), Pair(added[0], kings));
    }

    private static (RowPair Removed0, RowPair Removed1, RowPair Added) ExtractCapture(Position position, string uci, KingBuckets kings)
    {
        var (removed, added) = ParseDelta(position, uci);
        return (Pair(removed[0], kings), Pair(removed[1], kings), Pair(added[0], kings));
    }

    private static (RowPair Removed0, RowPair Removed1, RowPair Added0, RowPair Added1) ExtractCastle(Position position, string uci, KingBuckets kings)
    {
        var (removed, added) = ParseDelta(position, uci);
        return (Pair(removed[0], kings), Pair(removed[1], kings), Pair(added[0], kings), Pair(added[1], kings));
    }

    private static MoveDelta ParseDelta(Position position, string uci)
    {
        var game = new Game(position);
        if (!game.TryParseUciMove(uci, out var move))
        {
            throw new InvalidOperationException($"Could not parse benchmark move {uci}.");
        }

        return MoveDelta.From(move);
    }

    private static RowPair Pair(SquarePiece piece, KingBuckets kings)
    {
        var index = FeatureTable.Index(piece.PieceType, piece.Square);
        return new RowPair(kings.White.Row(FeatureTable.White[index]), kings.Black.Row(FeatureTable.Black[index]));
    }

    private static int WhiteRow(PieceType pieceType, Square square, KingBucket king) =>
        king.Row(FeatureTable.White[FeatureTable.Index(pieceType, square)]);

    private static int[] CollectWhiteRows(Position position, KingBucket king)
    {
        var rows = new List<int>(32);
        var features = FeatureTable.White;
        for (var pieceType = PieceType.WhitePawn; pieceType <= PieceType.BlackKing; pieceType++)
        {
            var pieces = position.GetPieceBitboard(pieceType);
            while (pieces.IsNotEmpty())
            {
                rows.Add(king.Row(features[FeatureTable.Index(pieceType, pieces.GetFirstSquare())]));
                pieces &= pieces - 1;
            }
        }

        return [.. rows];
    }

    private readonly record struct RowPair(int White, int Black);
}
