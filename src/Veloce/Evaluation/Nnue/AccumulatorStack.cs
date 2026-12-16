using System.Runtime.CompilerServices;
using ChessLite;
using ChessLite.Movement;
using ChessLite.Primitives;
using ChessLite.State;
using Veloce.Engine;

namespace Veloce.Evaluation.Nnue;

internal sealed class AccumulatorStack<TKernel>(Network network, int capacity)
    where TKernel : IKernel
{
    private const int RefreshSlotCount = 2 * KingBucket.CacheSlotCount;

    private readonly CacheAlignedArray<Accumulator> _entries = new(capacity);
    private readonly CacheAlignedArray<HiddenLayer> _refreshLayers = CreateRefreshLayers(network.FeatureBias);
    private readonly PiecePlacement[] _refreshPieces = new PiecePlacement[RefreshSlotCount];

    public Network Network => network;

    public ref readonly Accumulator this[int ply] => ref _entries[ply];

    public void Refresh(Position position)
    {
        ref var entry = ref _entries[0];
        var kings = KingBuckets.Of(position);
        Rebuild(ref entry.White, position, white: true, kings.White);
        Rebuild(ref entry.Black, position, white: false, kings.Black);
    }

    public void Apply(int ply, MoveDelta delta, Position after)
    {
        ref readonly var source = ref _entries[ply];
        ref var target = ref _entries[ply + 1];
        if (delta.IsEmpty)
        {
            target.White = source.White;
            target.Black = source.Black;
            return;
        }

        var kings = KingBuckets.Of(after);
        var (removed, added) = delta;
        Update(source, ref target, removed, added, kings);

        var (from, mover) = removed[0];
        if (mover == PieceType.WhiteKing && FeatureTable.WhiteKing(from) != kings.White)
        {
            Rebuild(ref target.White, after, white: true, kings.White);
        }
        else if (mover == PieceType.BlackKing && FeatureTable.BlackKing(from) != kings.Black)
        {
            Rebuild(ref target.Black, after, white: false, kings.Black);
        }
    }

    public int Evaluate(int ply, Position position)
    {
        ref readonly var entry = ref _entries[ply];
        var whiteToMove = position.SideToMove == PlayerColor.White;
        ref readonly var us = ref whiteToMove ? ref entry.White : ref entry.Black;
        ref readonly var them = ref whiteToMove ? ref entry.Black : ref entry.White;
        var bucket = network.GetOutputBucket(position.AllPieces.Count());
        var sum = TKernel.ScreluDot(us, bucket.UsWeights) + TKernel.ScreluDot(them, bucket.ThemWeights);
        var scaled = (sum / Network.QA + bucket.Bias) * Network.EvalScale / (Network.QA * Network.QB);
        return (int)Math.Clamp(scaled, -Score.MaxStaticEvaluation, Score.MaxStaticEvaluation);
    }

    private void Update(in Accumulator source, ref Accumulator target, SquarePieceList removed, SquarePieceList added, KingBuckets kings)
    {
        if (removed.Count == 1)
        {
            TKernel.SubAdd(source, ref target, Rows(removed[0], kings), Rows(added[0], kings));
        }
        else if (added.Count == 1)
        {
            TKernel.SubSubAdd(source, ref target, Rows(removed[0], kings), Rows(removed[1], kings), Rows(added[0], kings));
        }
        else
        {
            TKernel.SubSubAddAdd(
                source,
                ref target,
                Rows(removed[0], kings),
                Rows(removed[1], kings),
                Rows(added[0], kings),
                Rows(added[1], kings));
        }
    }

    private void Rebuild(ref HiddenLayer target, Position position, bool white, KingBucket king)
    {
        var slot = king.CacheSlot + (white ? 0 : KingBucket.CacheSlotCount);
        ref var layer = ref _refreshLayers[slot];
        ref var placement = ref _refreshPieces[slot];
        var features = white ? FeatureTable.White : FeatureTable.Black;
        Span<int> removed = stackalloc int[FeatureTable.SquareCount];
        Span<int> added = stackalloc int[FeatureTable.SquareCount];
        var removedCount = 0;
        var addedCount = 0;
        for (var pieceType = PieceType.WhitePawn; pieceType <= PieceType.BlackKing; pieceType++)
        {
            var index = pieceType - PieceType.WhitePawn;
            var previous = placement[index];
            var pieces = position.GetPieceBitboard(pieceType);
            if (pieces != previous)
            {
                AppendRows(removed, ref removedCount, pieceType, previous & ~pieces, features, king);
                AppendRows(added, ref addedCount, pieceType, pieces & ~previous, features, king);
                placement[index] = pieces;
            }
        }

        if (removedCount + addedCount != 0)
        {
            TKernel.UpdateRows(ref layer, network.FeatureWeights, removed[..removedCount], added[..addedCount]);
        }

        target = layer;
    }

    private static void AppendRows(Span<int> rows, ref int count, PieceType pieceType, Bitboard pieces, ReadOnlySpan<int> features, KingBucket king)
    {
        while (pieces.IsNotEmpty())
        {
            var index = FeatureTable.Index(pieceType, pieces.GetFirstSquare());
            rows[count++] = king.Row(features[index]);
            pieces &= pieces - 1;
        }
    }

    private static CacheAlignedArray<HiddenLayer> CreateRefreshLayers(in HiddenLayer bias)
    {
        var layers = new CacheAlignedArray<HiddenLayer>(RefreshSlotCount);
        layers.AsSpan().Fill(bias);
        return layers;
    }

    private FeatureRows Rows(SquarePiece piece, KingBuckets kings)
    {
        var index = FeatureTable.Index(piece.PieceType, piece.Square);
        var rows = network.FeatureWeights;
        return new FeatureRows(in rows[kings.White.Row(FeatureTable.White[index])], in rows[kings.Black.Row(FeatureTable.Black[index])]);
    }

    [InlineArray((int)PieceType.BlackKing - (int)PieceType.WhitePawn + 1)]
    private struct PiecePlacement
    {
        private Bitboard _element0;
    }
}
