namespace Veloce.Tablebases;

internal sealed class SyzygyEncoding
{
    public const int MaxPieces = 7;

    private const int KingPairPlacements = 462;
    private const int ThreeUniquePiecePlacements = 31332;

    private static readonly long[,] Binomial = CreateBinomial();
    private static readonly long[,] LeadingPawnIndex = new long[6, 24];
    private static readonly long[,] LeadingPawnFileSize = new long[6, 4];

    private readonly byte[] _groupSizes = new byte[MaxPieces];
    private readonly long[] _factors = new long[MaxPieces];

    public byte[] Pieces { get; } = new byte[MaxPieces];

    static SyzygyEncoding()
    {
        for (var pawns = 0; pawns < 6; pawns++)
        {
            long size = 0;
            for (var slot = 0; slot < 24; slot++)
            {
                LeadingPawnIndex[pawns, slot] = size;
                size += Binomial[pawns, PawnTwist[(1 + slot % 6) * 8 + slot / 6]];
                if ((slot + 1) % 6 == 0)
                {
                    LeadingPawnFileSize[pawns, slot / 6] = size;
                    size = 0;
                }
            }
        }
    }

    private static ReadOnlySpan<byte> Triangle =>
    [
        6, 0, 1, 2, 2, 1, 0, 6,
        0, 7, 3, 4, 4, 3, 7, 0,
        1, 3, 8, 5, 5, 8, 3, 1,
        2, 4, 5, 9, 9, 5, 4, 2,
        2, 4, 5, 9, 9, 5, 4, 2,
        1, 3, 8, 5, 5, 8, 3, 1,
        0, 7, 3, 4, 4, 3, 7, 0,
        6, 0, 1, 2, 2, 1, 0, 6,
    ];

    private static ReadOnlySpan<byte> Lower =>
    [
        28,  0,  1,  2,  3,  4,  5,  6,
         0, 29,  7,  8,  9, 10, 11, 12,
         1,  7, 30, 13, 14, 15, 16, 17,
         2,  8, 13, 31, 18, 19, 20, 21,
         3,  9, 14, 18, 32, 22, 23, 24,
         4, 10, 15, 19, 22, 33, 25, 26,
         5, 11, 16, 20, 23, 25, 34, 27,
         6, 12, 17, 21, 24, 26, 27, 35,
    ];

    private static ReadOnlySpan<byte> Diag =>
    [
         0,  0,  0,  0,  0,  0,  0,  8,
         0,  1,  0,  0,  0,  0,  9,  0,
         0,  0,  2,  0,  0, 10,  0,  0,
         0,  0,  0,  3, 11,  0,  0,  0,
         0,  0,  0, 12,  4,  0,  0,  0,
         0,  0, 13,  0,  0,  5,  0,  0,
         0, 14,  0,  0,  0,  0,  6,  0,
        15,  0,  0,  0,  0,  0,  0,  7,
    ];

    private static ReadOnlySpan<byte> Flap =>
    [
        0,  0,  0,  0,  0,  0,  0, 0,
        0,  6, 12, 18, 18, 12,  6, 0,
        1,  7, 13, 19, 19, 13,  7, 1,
        2,  8, 14, 20, 20, 14,  8, 2,
        3,  9, 15, 21, 21, 15,  9, 3,
        4, 10, 16, 22, 22, 16, 10, 4,
        5, 11, 17, 23, 23, 17, 11, 5,
        0,  0,  0,  0,  0,  0,  0, 0,
    ];

    private static ReadOnlySpan<byte> PawnTwist =>
    [
         0,  0,  0,  0,  0,  0,  0,  0,
        47, 35, 23, 11, 10, 22, 34, 46,
        45, 33, 21,  9,  8, 20, 32, 44,
        43, 31, 19,  7,  6, 18, 30, 42,
        41, 29, 17,  5,  4, 16, 28, 40,
        39, 27, 15,  3,  2, 14, 26, 38,
        37, 25, 13,  1,  0, 12, 24, 36,
         0,  0,  0,  0,  0,  0,  0,  0,
    ];

    private static ReadOnlySpan<byte> FileToFile => [0, 1, 2, 3, 3, 2, 1, 0];

    private static ReadOnlySpan<short> KingPairIndex =>
    [
         -1,  -1,  -1,   0,   1,   2,   3,   4,
         -1,  -1,  -1,   5,   6,   7,   8,   9,
         10,  11,  12,  13,  14,  15,  16,  17,
         18,  19,  20,  21,  22,  23,  24,  25,
         26,  27,  28,  29,  30,  31,  32,  33,
         34,  35,  36,  37,  38,  39,  40,  41,
         42,  43,  44,  45,  46,  47,  48,  49,
         50,  51,  52,  53,  54,  55,  56,  57,

         58,  -1,  -1,  -1,  59,  60,  61,  62,
         63,  -1,  -1,  -1,  64,  65,  66,  67,
         68,  69,  70,  71,  72,  73,  74,  75,
         76,  77,  78,  79,  80,  81,  82,  83,
         84,  85,  86,  87,  88,  89,  90,  91,
         92,  93,  94,  95,  96,  97,  98,  99,
        100, 101, 102, 103, 104, 105, 106, 107,
        108, 109, 110, 111, 112, 113, 114, 115,

        116, 117,  -1,  -1,  -1, 118, 119, 120,
        121, 122,  -1,  -1,  -1, 123, 124, 125,
        126, 127, 128, 129, 130, 131, 132, 133,
        134, 135, 136, 137, 138, 139, 140, 141,
        142, 143, 144, 145, 146, 147, 148, 149,
        150, 151, 152, 153, 154, 155, 156, 157,
        158, 159, 160, 161, 162, 163, 164, 165,
        166, 167, 168, 169, 170, 171, 172, 173,

        174,  -1,  -1,  -1, 175, 176, 177, 178,
        179,  -1,  -1,  -1, 180, 181, 182, 183,
        184,  -1,  -1,  -1, 185, 186, 187, 188,
        189, 190, 191, 192, 193, 194, 195, 196,
        197, 198, 199, 200, 201, 202, 203, 204,
        205, 206, 207, 208, 209, 210, 211, 212,
        213, 214, 215, 216, 217, 218, 219, 220,
        221, 222, 223, 224, 225, 226, 227, 228,

        229, 230,  -1,  -1,  -1, 231, 232, 233,
        234, 235,  -1,  -1,  -1, 236, 237, 238,
        239, 240,  -1,  -1,  -1, 241, 242, 243,
        244, 245, 246, 247, 248, 249, 250, 251,
        252, 253, 254, 255, 256, 257, 258, 259,
        260, 261, 262, 263, 264, 265, 266, 267,
        268, 269, 270, 271, 272, 273, 274, 275,
        276, 277, 278, 279, 280, 281, 282, 283,

        284, 285, 286, 287, 288, 289, 290, 291,
        292, 293,  -1,  -1,  -1, 294, 295, 296,
        297, 298,  -1,  -1,  -1, 299, 300, 301,
        302, 303,  -1,  -1,  -1, 304, 305, 306,
        307, 308, 309, 310, 311, 312, 313, 314,
        315, 316, 317, 318, 319, 320, 321, 322,
        323, 324, 325, 326, 327, 328, 329, 330,
        331, 332, 333, 334, 335, 336, 337, 338,

         -1,  -1, 339, 340, 341, 342, 343, 344,
         -1,  -1, 345, 346, 347, 348, 349, 350,
         -1,  -1, 441, 351, 352, 353, 354, 355,
         -1,  -1,  -1, 442, 356, 357, 358, 359,
         -1,  -1,  -1,  -1, 443, 360, 361, 362,
         -1,  -1,  -1,  -1,  -1, 444, 363, 364,
         -1,  -1,  -1,  -1,  -1,  -1, 445, 365,
         -1,  -1,  -1,  -1,  -1,  -1,  -1, 446,

         -1,  -1,  -1, 366, 367, 368, 369, 370,
         -1,  -1,  -1, 371, 372, 373, 374, 375,
         -1,  -1,  -1, 376, 377, 378, 379, 380,
         -1,  -1,  -1, 447, 381, 382, 383, 384,
         -1,  -1,  -1,  -1, 448, 385, 386, 387,
         -1,  -1,  -1,  -1,  -1, 449, 388, 389,
         -1,  -1,  -1,  -1,  -1,  -1, 450, 390,
         -1,  -1,  -1,  -1,  -1,  -1,  -1, 451,

        452, 391, 392, 393, 394, 395, 396, 397,
         -1,  -1,  -1,  -1, 398, 399, 400, 401,
         -1,  -1,  -1,  -1, 402, 403, 404, 405,
         -1,  -1,  -1,  -1, 406, 407, 408, 409,
         -1,  -1,  -1,  -1, 453, 410, 411, 412,
         -1,  -1,  -1,  -1,  -1, 454, 413, 414,
         -1,  -1,  -1,  -1,  -1,  -1, 455, 415,
         -1,  -1,  -1,  -1,  -1,  -1,  -1, 456,

        457, 416, 417, 418, 419, 420, 421, 422,
         -1, 458, 423, 424, 425, 426, 427, 428,
         -1,  -1,  -1,  -1,  -1, 429, 430, 431,
         -1,  -1,  -1,  -1,  -1, 432, 433, 434,
         -1,  -1,  -1,  -1,  -1, 435, 436, 437,
         -1,  -1,  -1,  -1,  -1, 459, 438, 439,
         -1,  -1,  -1,  -1,  -1,  -1, 460, 440,
         -1,  -1,  -1,  -1,  -1,  -1,  -1, 461,
    ];

    public SyzygyEncoding(ReadOnlySpan<byte> header, int shift, int file, SyzygyMaterial material, out long tableSize)
    {
        var pieceCount = material.PieceCount;
        var hasOtherPawns = material.HasPawns && material.OtherPawns > 0;
        var piecesStart = hasOtherPawns ? 2 : 1;
        for (var i = 0; i < pieceCount; i++)
        {
            Pieces[i] = (byte)((header[piecesStart + i] >> shift) & 0x0f);
        }

        var leadingOrder = (header[0] >> shift) & 0x0f;
        var otherPawnsOrder = hasOtherPawns ? (header[1] >> shift) & 0x0f : 0x0f;

        var placed = material.HasPawns ? material.LeadingPawns : material.OnlyKingsAreUnique ? 2 : 3;
        if (!ListsEachPieceInOneRun(Pieces.AsSpan(0, pieceCount), material) || !LeadsWithExpectedPieces(material))
        {
            throw new InvalidDataException($"Corrupted tablebase piece list for {material.Name}.");
        }

        _groupSizes[0] = (byte)placed;
        var groupCount = 1;
        if (hasOtherPawns)
        {
            _groupSizes[placed] = (byte)material.OtherPawns;
            placed += material.OtherPawns;
            groupCount++;
        }

        for (var i = placed; i < pieceCount; i += _groupSizes[i])
        {
            for (var j = i; j < pieceCount && Pieces[j] == Pieces[i]; j++)
            {
                _groupSizes[i]++;
            }

            groupCount++;
        }

        if (leadingOrder >= groupCount || (hasOtherPawns && (otherPawnsOrder >= groupCount || otherPawnsOrder == leadingOrder)))
        {
            throw new InvalidDataException($"Corrupted tablebase group order for {material.Name}.");
        }

        var freeSquares = 64 - placed;
        tableSize = 1;
        for (var i = 0; placed < pieceCount || i == leadingOrder || i == otherPawnsOrder; i++)
        {
            if (i == leadingOrder)
            {
                _factors[0] = tableSize;
                tableSize *= material.HasPawns ? LeadingPawnFileSize[_groupSizes[0] - 1, file]
                    : material.OnlyKingsAreUnique ? KingPairPlacements
                    : ThreeUniquePiecePlacements;
            }
            else if (i == otherPawnsOrder)
            {
                _factors[_groupSizes[0]] = tableSize;
                tableSize *= Placements(_groupSizes[_groupSizes[0]], 48 - _groupSizes[0]);
            }
            else
            {
                _factors[placed] = tableSize;
                tableSize *= Placements(_groupSizes[placed], freeSquares);
                freeSquares -= _groupSizes[placed];
                placed += _groupSizes[placed];
            }
        }
    }

    public static int LeadingPawnFile(Span<int> squares, int leadingPawns)
    {
        for (var i = 1; i < leadingPawns; i++)
        {
            if (Flap[squares[0]] > Flap[squares[i]])
            {
                (squares[0], squares[i]) = (squares[i], squares[0]);
            }
        }

        return FileToFile[squares[0] & 7];
    }

    public long Encode(Span<int> squares, SyzygyMaterial material)
    {
        var pieceCount = material.PieceCount;
        if ((squares[0] & 0x04) != 0)
        {
            for (var i = 0; i < pieceCount; i++)
            {
                squares[i] ^= 0x07;
            }
        }

        long index;
        int placed;
        if (material.HasPawns)
        {
            placed = material.LeadingPawns;
            for (var i = 1; i < placed; i++)
            {
                for (var j = i + 1; j < placed; j++)
                {
                    if (PawnTwist[squares[i]] < PawnTwist[squares[j]])
                    {
                        (squares[i], squares[j]) = (squares[j], squares[i]);
                    }
                }
            }

            index = LeadingPawnIndex[placed - 1, Flap[squares[0]]];
            for (var i = 1; i < placed; i++)
            {
                index += Binomial[placed - i, PawnTwist[squares[i]]];
            }

            index *= _factors[0];

            if (material.OtherPawns > 0)
            {
                var end = placed + material.OtherPawns;
                index += GroupIndex(squares, placed, end, squareOffset: 8) * _factors[placed];
                placed = end;
            }
        }
        else
        {
            index = EncodeLeadingPieces(squares, material) * _factors[0];
            placed = material.OnlyKingsAreUnique ? 2 : 3;
        }

        while (placed < pieceCount)
        {
            var end = placed + _groupSizes[placed];
            index += GroupIndex(squares, placed, end, squareOffset: 0) * _factors[placed];
            placed = end;
        }

        return index;
    }

    private bool LeadsWithExpectedPieces(SyzygyMaterial material)
    {
        if (!material.HasPawns)
        {
            return !material.OnlyKingsAreUnique || (material.CountOf(Pieces[0]) == 1 && material.CountOf(Pieces[1]) == 1);
        }

        return material.IsLeadingPawn(Pieces[0])
            && (material.OtherPawns == 0 || Pieces[material.LeadingPawns] == (Pieces[0] ^ SyzygyMaterial.BlackPieceCode));
    }

    private static bool ListsEachPieceInOneRun(ReadOnlySpan<byte> pieces, SyzygyMaterial material)
    {
        var listedCodes = 0;
        for (var i = 0; i < pieces.Length;)
        {
            var code = pieces[i];
            var run = 1;
            while (i + run < pieces.Length && pieces[i + run] == code)
            {
                run++;
            }

            if ((listedCodes & (1 << code)) != 0 || run != material.CountOf(code))
            {
                return false;
            }

            listedCodes |= 1 << code;
            i += run;
        }

        return true;
    }

    private static long EncodeLeadingPieces(Span<int> squares, SyzygyMaterial material)
    {
        var pieceCount = material.PieceCount;
        if ((squares[0] & 0x20) != 0)
        {
            for (var i = 0; i < pieceCount; i++)
            {
                squares[i] ^= 0x38;
            }
        }

        var leading = material.OnlyKingsAreUnique ? 2 : 3;
        for (var i = 0; i < pieceCount; i++)
        {
            var side = OffDiagonalSide(squares[i]);
            if (side == 0)
            {
                continue;
            }

            if (side > 0 && i < leading)
            {
                for (var j = 0; j < pieceCount; j++)
                {
                    squares[j] = FlipDiagonal(squares[j]);
                }
            }

            break;
        }

        if (material.OnlyKingsAreUnique)
        {
            return KingPairIndex[Triangle[squares[0]] * 64 + squares[1]];
        }

        var after1 = squares[1] > squares[0] ? 1 : 0;
        var after2 = (squares[2] > squares[0] ? 1 : 0) + (squares[2] > squares[1] ? 1 : 0);

        if (OffDiagonalSide(squares[0]) != 0)
        {
            return Triangle[squares[0]] * 63 * 62 + (squares[1] - after1) * 62 + (squares[2] - after2);
        }

        if (OffDiagonalSide(squares[1]) != 0)
        {
            return 6 * 63 * 62 + Diag[squares[0]] * 28 * 62 + Lower[squares[1]] * 62 + squares[2] - after2;
        }

        if (OffDiagonalSide(squares[2]) != 0)
        {
            return 6 * 63 * 62 + 4 * 28 * 62 + Diag[squares[0]] * 7 * 28 + (Diag[squares[1]] - after1) * 28 + Lower[squares[2]];
        }

        return 6 * 63 * 62 + 4 * 28 * 62 + 4 * 7 * 28 + Diag[squares[0]] * 7 * 6 + (Diag[squares[1]] - after1) * 6 + (Diag[squares[2]] - after2);
    }

    private static long GroupIndex(Span<int> squares, int start, int end, int squareOffset)
    {
        for (var i = start; i < end; i++)
        {
            for (var j = i + 1; j < end; j++)
            {
                if (squares[i] > squares[j])
                {
                    (squares[i], squares[j]) = (squares[j], squares[i]);
                }
            }
        }

        long index = 0;
        for (var i = start; i < end; i++)
        {
            var square = squares[i];
            var skipped = 0;
            for (var j = 0; j < start; j++)
            {
                skipped += square > squares[j] ? 1 : 0;
            }

            index += Binomial[i - start + 1, square - skipped - squareOffset];
        }

        return index;
    }

    private static int OffDiagonalSide(int square) => Math.Sign((square >> 3) - (square & 7));

    private static int FlipDiagonal(int square) => (square >> 3) | ((square & 7) << 3);

    private static long Placements(int pieces, int squares)
    {
        long numerator = squares;
        long denominator = 1;
        for (var i = 1; i < pieces; i++)
        {
            numerator *= squares - i;
            denominator *= i + 1;
        }

        return numerator / denominator;
    }

    private static long[,] CreateBinomial()
    {
        var binomial = new long[MaxPieces, 64];
        for (var k = 0; k < MaxPieces; k++)
        {
            for (var n = 0; n < 64; n++)
            {
                long numerator = 1;
                long denominator = 1;
                for (var i = 0; i < k; i++)
                {
                    numerator *= n - i;
                    denominator *= i + 1;
                }

                binomial[k, n] = numerator / denominator;
            }
        }

        return binomial;
    }
}
