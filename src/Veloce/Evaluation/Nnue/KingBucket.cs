using ChessLite.Primitives;
using ChessLite.State;

namespace Veloce.Evaluation.Nnue;

internal readonly struct KingBucket(int rowOffset, int mirror) : IEquatable<KingBucket>
{
    public const int CacheSlotCount = 2 * FeatureTable.BucketCount;

    private readonly int _rowOffset = rowOffset;
    private readonly int _mirror = mirror;

    public int CacheSlot => 2 * (_rowOffset / FeatureTable.Chess768Count) + (_mirror == 0 ? 0 : 1);

    public int Row(int feature) => _rowOffset + (feature ^ _mirror);

    public bool Equals(KingBucket other) => _rowOffset == other._rowOffset && _mirror == other._mirror;

    public override bool Equals(object? obj) => obj is KingBucket other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_rowOffset, _mirror);

    public static bool operator ==(KingBucket left, KingBucket right) => left.Equals(right);

    public static bool operator !=(KingBucket left, KingBucket right) => !left.Equals(right);
}

internal readonly struct KingBuckets(KingBucket white, KingBucket black)
{
    public readonly KingBucket White = white;
    public readonly KingBucket Black = black;

    public static KingBuckets Of(Position position) => new(
        FeatureTable.WhiteKing(position.WhiteKing.GetFirstSquare()),
        FeatureTable.BlackKing(position.BlackKing.GetFirstSquare()));
}
