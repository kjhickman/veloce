using ChessLite.Primitives;

namespace Veloce.Evaluation.Nnue;

internal static class FeatureTable
{
    private const int SquareCount = 64;
    private const int PieceKindCount = 6;
    private const int OpponentOffset = PieceKindCount * SquareCount;
    private const int PerspectiveLength = ((int)PieceType.BlackKing + 1) * SquareCount;
    private const int VerticalFlip = 56;

    private static readonly int[] Features = CreateFeatures();

    public static ReadOnlySpan<int> White => Features.AsSpan(0, PerspectiveLength);

    public static ReadOnlySpan<int> Black => Features.AsSpan(PerspectiveLength);

    public static int Index(PieceType pieceType, Square square) => (int)pieceType * SquareCount + (int)square;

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
