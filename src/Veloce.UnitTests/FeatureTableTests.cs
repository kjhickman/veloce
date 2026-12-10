using ChessLite;
using ChessLite.Parsing;
using ChessLite.Primitives;
using Veloce.Evaluation.Nnue;

namespace Veloce.UnitTests;

public class FeatureTableTests
{
    private static ReadOnlySpan<byte> FourBucketLayout =>
    [
        0, 0, 1, 1,
        2, 2, 2, 2,
        3, 3, 3, 3,
        3, 3, 3, 3,
        3, 3, 3, 3,
        3, 3, 3, 3,
        3, 3, 3, 3,
        3, 3, 3, 3,
    ];

    [Test]
    [Arguments(PieceType.WhitePawn, Square.e2, 2316, 2740)]
    [Arguments(PieceType.WhiteKnight, Square.g1, 2374, 2814)]
    [Arguments(PieceType.BlackQueen, Square.d8, 3003, 2563)]
    [Arguments(PieceType.BlackKing, Square.e8, 3068, 2628)]
    public Task Features_WithKingsOnQueenside_MatchBulletRows(PieceType pieceType, Square square, int whiteFeature, int blackFeature) =>
        FeaturesMatchRows(Square.d1, Square.d8, pieceType, square, whiteFeature, blackFeature);

    [Test]
    [Arguments(Square.e1, Square.e8, PieceType.WhitePawn, Square.e2, 2315, 2739)]
    [Arguments(Square.g1, Square.c8, PieceType.WhiteKnight, Square.g1, 833, 2046)]
    [Arguments(Square.g2, Square.c8, PieceType.WhiteKnight, Square.g1, 3137, 2046)]
    [Arguments(Square.c4, Square.c8, PieceType.WhiteKnight, Square.g1, 5446, 2046)]
    [Arguments(Square.e1, Square.e8, PieceType.BlackQueen, Square.d8, 3004, 2564)]
    [Arguments(Square.a1, Square.e8, PieceType.BlackKing, Square.e8, 764, 2627)]
    public Task Features_WithBucketOffsets_MatchBulletMirroredRows(Square whiteKing, Square blackKing, PieceType pieceType, Square square, int whiteRow, int blackRow) =>
        FeaturesMatchRows(whiteKing, blackKing, pieceType, square, whiteRow, blackRow);

    [Test]
    public async Task BucketCount_MatchesLayout() =>
        await Assert.That(FeatureTable.BucketLayout.ToArray().Max() + 1).IsEqualTo(FeatureTable.BucketCount);

    [Test]
    public async Task CreateKingBuckets_UsesEachKingsOwnRankAndMirrorsItsFile()
    {
        var buckets = FeatureTable.CreateKingBuckets(FourBucketLayout);
        await Assert.That(buckets[(int)Square.a1].Row(12)).IsEqualTo(12);
        await Assert.That(buckets[(int)Square.h1].Row(12)).IsEqualTo(11);
        await Assert.That(buckets[(int)Square.d1].Row(12)).IsEqualTo(780);
        await Assert.That(buckets[(int)Square.e1].Row(12)).IsEqualTo(779);
        await Assert.That(buckets[(int)Square.d1] != buckets[(int)Square.e1]).IsTrue();
        await Assert.That(buckets[(int)Square.c1].Row(12)).IsEqualTo(780);
        await Assert.That(buckets[(int)Square.c2].Row(12)).IsEqualTo(1548);
        await Assert.That(buckets[FeatureTable.SquareCount + (int)Square.c8].Row(12)).IsEqualTo(780);
        await Assert.That(buckets[FeatureTable.SquareCount + (int)Square.c1].Row(12)).IsEqualTo(2316);

        for (var square = 0; square < buckets.Length; square++)
        {
            await Assert.That(buckets[square].Row(12) ^ 7).IsEqualTo(buckets[square ^ 7].Row(12));
        }
    }

    [Test]
    [Arguments(true, "b1b2")]
    [Arguments(false, "b8b7")]
    public async Task KingMove_WithinSameFile_CanChangeBucket(bool white, string move)
    {
        var game = new Game(Fen.Parse($"1k6/8/8/8/8/8/8/1K6 {(white ? "w" : "b")} - - 0 1"));
        var buckets = FeatureTable.CreateKingBuckets(FourBucketLayout);
        var before = Frame();
        game.MakeUciMove(move);
        var after = Frame();

        await Assert.That(before.Row(12)).IsEqualTo(12);
        await Assert.That(after.Row(12)).IsEqualTo(1548);
        await Assert.That(before != after).IsTrue();

        KingBucket Frame() => white
            ? buckets[(int)game.Position.WhiteKing.GetFirstSquare()]
            : buckets[FeatureTable.SquareCount + (int)game.Position.BlackKing.GetFirstSquare()];
    }

    private static async Task FeaturesMatchRows(Square whiteKing, Square blackKing, PieceType pieceType, Square square, int whiteRow, int blackRow)
    {
        var index = FeatureTable.Index(pieceType, square);
        await Assert.That(FeatureTable.WhiteKing(whiteKing).Row(FeatureTable.White[index])).IsEqualTo(whiteRow);
        await Assert.That(FeatureTable.BlackKing(blackKing).Row(FeatureTable.Black[index])).IsEqualTo(blackRow);
    }
}
