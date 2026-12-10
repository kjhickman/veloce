using ChessLite.Primitives;

namespace Veloce.Evaluation.Nnue;

internal static class FeatureTable
{
    public const int SquareCount = 64;
    public const int Chess768Count = 768;
    public const int BucketCount = 10;

    private const int PieceKindCount = 6;
    private const int OpponentOffset = PieceKindCount * SquareCount;
    private const int PerspectiveLength = ((int)PieceType.BlackKing + 1) * SquareCount;
    private const int VerticalFlip = 56;
    private const int HorizontalFlip = 7;
    private const int HalfFiles = 4;

    public static ReadOnlySpan<byte> BucketLayout =>
    [
        0, 1, 2, 3,
        4, 4, 5, 5,
        6, 6, 6, 6,
        7, 7, 7, 7,
        8, 8, 8, 8,
        8, 8, 8, 8,
        9, 9, 9, 9,
        9, 9, 9, 9,
    ];

    private static readonly int[] Features = CreateFeatures();
    private static readonly KingBucket[] KingBuckets = CreateKingBuckets(BucketLayout);

    public static ReadOnlySpan<int> White => Features.AsSpan(0, PerspectiveLength);

    public static ReadOnlySpan<int> Black => Features.AsSpan(PerspectiveLength);

    public static int Index(PieceType pieceType, Square square) => (int)pieceType * SquareCount + (int)square;

    public static KingBucket WhiteKing(Square square) => KingBuckets[(int)square];

    public static KingBucket BlackKing(Square square) => KingBuckets[SquareCount + (int)square];

    internal static KingBucket[] CreateKingBuckets(ReadOnlySpan<byte> layout)
    {
        var buckets = new KingBucket[2 * SquareCount];
        for (var square = 0; square < SquareCount; square++)
        {
            buckets[square] = Bucket(square, layout);
            buckets[SquareCount + square] = Bucket(square ^ VerticalFlip, layout);
        }

        return buckets;
    }

    private static KingBucket Bucket(int square, ReadOnlySpan<byte> layout)
    {
        var file = square & HorizontalFlip;
        var mirror = file < HalfFiles ? 0 : HorizontalFlip;
        var bucket = layout[square / 8 * HalfFiles + (file ^ mirror)];
        return new KingBucket(bucket * Chess768Count, mirror);
    }

    private static int[] CreateFeatures()
    {
        var features = new int[2 * PerspectiveLength];
        for (var pieceType = PieceType.WhitePawn; pieceType <= PieceType.BlackKing; pieceType++)
        {
            var isWhite = pieceType <= PieceType.WhiteKing;
            var kindOffset = ((int)pieceType - 1) % PieceKindCount * SquareCount;
            for (var square = Square.a1; square <= Square.h8; square++)
            {
                var index = Index(pieceType, square);
                features[index] = (isWhite ? 0 : OpponentOffset) + kindOffset + (int)square;
                features[PerspectiveLength + index] = (isWhite ? OpponentOffset : 0) + kindOffset + ((int)square ^ VerticalFlip);
            }
        }

        return features;
    }
}
