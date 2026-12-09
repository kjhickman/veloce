using System.Buffers.Binary;
using System.Numerics;
using ChessLite.Primitives;
using ChessLite.State;

namespace Veloce.Tablebases;

internal abstract unsafe class SyzygyTable : IDisposable
{
    private const int PawnFiles = 4;
    private const int MagicSize = 4;
    private const int LayoutOffset = MagicSize + 1;
    private const int SplitFlag = 1;
    private const int HasPawnsFlag = 2;
    private const int ChecksumSize = 16;
    private const int RankMirror = 0x38;

    private readonly MappedFile _file;

    protected SyzygyTable(MappedFile file, SyzygyMaterial material, uint magic)
    {
        _file = file;
        Material = material;
        Require(LayoutOffset);
        var layoutFlags = file.Start[MagicSize];
        if (BinaryPrimitives.ReadUInt32LittleEndian(Bytes(0, MagicSize)) != magic
            || ((layoutFlags & HasPawnsFlag) != 0) != material.HasPawns
            || ((layoutFlags & SplitFlag) != 0) == material.IsSymmetric)
        {
            throw new InvalidDataException($"Corrupted tablebase file for {material.Name}.");
        }
    }

    protected SyzygyMaterial Material { get; }

    protected int FileCount => Material.HasPawns ? PawnFiles : 1;

    private int EncodingHeaderSize => Material.PieceCount + 1 + (Material.HasPawns && Material.OtherPawns > 0 ? 1 : 0);

    public void Dispose() => _file.Dispose();

    protected static T? TryOpen<T>(string path, Func<MappedFile, T> read)
        where T : SyzygyTable
    {
        MappedFile? file = null;
        try
        {
            file = new MappedFile(path);
            return read(file);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            file?.Dispose();
            return null;
        }
    }

    protected long[] ReadEncodings(SyzygyEncoding[] encodings, int sides, out long offset)
    {
        var sizes = new long[encodings.Length];
        offset = LayoutOffset;
        for (var file = 0; file < FileCount; file++)
        {
            Require(offset + EncodingHeaderSize);
            for (var side = 0; side < sides; side++)
            {
                var index = file + FileCount * side;
                encodings[index] = new SyzygyEncoding(Bytes(offset, EncodingHeaderSize), shift: 4 * side, file, Material, out sizes[index]);
                if (Material.HasPawns && encodings[index].Pieces[0] != encodings[0].Pieces[0])
                {
                    throw new InvalidDataException($"Corrupted tablebase leading pawn for {Material.Name}.");
                }
            }

            offset += EncodingHeaderSize;
        }

        offset += offset & 1;
        return sizes;
    }

    protected void PlaceTables(PairsData[] pairs, int sides, ref long offset)
    {
        foreach (var index in LayoutOrder(sides))
        {
            pairs[index].PlaceIndexTable(ref offset);
        }

        foreach (var index in LayoutOrder(sides))
        {
            pairs[index].PlaceSizeTable(ref offset);
        }

        foreach (var index in LayoutOrder(sides))
        {
            pairs[index].PlaceData(ref offset);
        }

        Require(checked(offset + ChecksumSize));
    }

    protected int[] LayoutOrder(int sides)
    {
        var order = new int[FileCount * sides];
        for (var file = 0; file < FileCount; file++)
        {
            for (var side = 0; side < sides; side++)
            {
                order[file * sides + side] = file + FileCount * side;
            }
        }

        return order;
    }

    protected void Require(long endOffset)
    {
        if (endOffset < 0 || endOffset > _file.Length)
        {
            throw new InvalidDataException($"Truncated tablebase file for {Material.Name}.");
        }
    }

    protected ReadOnlySpan<byte> Bytes(long offset, int length) => new(_file.Start + offset, length);

    protected void Orient(Position position, ulong key, out bool flip, out bool blackSide)
    {
        if (Material.IsSymmetric)
        {
            flip = !position.WhiteToMove;
            blackSide = false;
        }
        else
        {
            flip = key != Material.Key;
            blackSide = position.WhiteToMove == flip;
        }
    }

    protected int FillLeadingPawns(Position position, SyzygyEncoding encoding, bool flip, Span<int> squares)
    {
        return FillSquares(position, encoding, flip, flip ? RankMirror : 0, squares, 0);
    }

    protected void FillRemainingSquares(Position position, SyzygyEncoding encoding, bool flip, Span<int> squares, int filled)
    {
        var mirror = Material.HasPawns && flip ? RankMirror : 0;
        while (filled < Material.PieceCount)
        {
            filled = FillSquares(position, encoding, flip, mirror, squares, filled);
        }
    }

    private static int FillSquares(Position position, SyzygyEncoding encoding, bool flip, int mirror, Span<int> squares, int filled)
    {
        var pieceCode = encoding.Pieces[filled];
        var isWhite = (pieceCode & SyzygyMaterial.BlackPieceCode) == 0 != flip;
        var pieceType = (PieceType)((pieceCode & 7) + (isWhite ? 0 : PieceType.BlackPawn - PieceType.WhitePawn));
        ulong pieces = position.GetPieceBitboard(pieceType);
        do
        {
            squares[filled++] = BitOperations.TrailingZeroCount(pieces) ^ mirror;
            pieces &= pieces - 1;
        }
        while (pieces != 0);

        return filled;
    }
}

internal sealed class WdlTable : SyzygyTable
{
    private const uint Magic = 0x5d23e871;

    private readonly SyzygyEncoding[] _encodings;
    private readonly PairsData[] _pairs;

    private WdlTable(MappedFile file, SyzygyMaterial material)
        : base(file, material, Magic)
    {
        var sides = material.IsSymmetric ? 1 : 2;
        _encodings = new SyzygyEncoding[FileCount * sides];
        _pairs = new PairsData[_encodings.Length];

        var sizes = ReadEncodings(_encodings, sides, out var offset);
        foreach (var index in LayoutOrder(sides))
        {
            _pairs[index] = PairsData.Read(file, ref offset, sizes[index], isWdl: true, out _);
        }

        PlaceTables(_pairs, sides, ref offset);
    }

    public static WdlTable? TryOpen(string path, SyzygyMaterial material)
    {
        return TryOpen(path, file => new WdlTable(file, material));
    }

    public int Probe(Position position, ulong key)
    {
        Orient(position, key, out var flip, out var blackSide);
        Span<int> squares = stackalloc int[SyzygyEncoding.MaxPieces];
        var index = blackSide ? FileCount : 0;
        var filled = 0;
        if (Material.HasPawns)
        {
            filled = FillLeadingPawns(position, _encodings[0], flip, squares);
            index += SyzygyEncoding.LeadingPawnFile(squares, Material.LeadingPawns);
        }

        var encoding = _encodings[index];
        FillRemainingSquares(position, encoding, flip, squares, filled);
        return (byte)_pairs[index].Decompress(encoding.Encode(squares, Material)) - 2;
    }
}

internal sealed unsafe class DtzTable : SyzygyTable
{
    private const uint Magic = 0xa50c66d7;
    private const int StoresBlackToMoveFlag = 1;
    private const int MappedFlag = 2;
    private const int WinPliesFlag = 4;
    private const int LossPliesFlag = 8;
    private const int WideMapFlag = 16;
    private const int MapsPerFile = 4;

    private readonly SyzygyEncoding[] _encodings;
    private readonly PairsData[] _pairs;
    private readonly byte[] _flags;
    private readonly ushort[] _mapIndexes;
    private readonly byte* _map;

    private DtzTable(MappedFile file, SyzygyMaterial material)
        : base(file, material, Magic)
    {
        _encodings = new SyzygyEncoding[FileCount];
        _pairs = new PairsData[FileCount];
        _flags = new byte[FileCount];
        _mapIndexes = new ushort[FileCount * MapsPerFile];

        var sizes = ReadEncodings(_encodings, sides: 1, out var offset);
        for (var i = 0; i < FileCount; i++)
        {
            _pairs[i] = PairsData.Read(file, ref offset, sizes[i], isWdl: false, out _flags[i]);
        }

        var mapStart = offset;
        _map = file.Start + mapStart;
        for (var i = 0; i < FileCount; i++)
        {
            if ((_flags[i] & MappedFlag) == 0)
            {
                continue;
            }

            var isWide = (_flags[i] & WideMapFlag) != 0;
            if (isWide)
            {
                offset += offset & 1;
            }

            for (var map = 0; map < MapsPerFile; map++)
            {
                if (isWide)
                {
                    Require(offset + 2);
                    _mapIndexes[i * MapsPerFile + map] = (ushort)((offset - mapStart) / 2 + 1);
                    offset += 2 + 2 * BinaryPrimitives.ReadUInt16LittleEndian(Bytes(offset, 2));
                }
                else
                {
                    Require(offset + 1);
                    _mapIndexes[i * MapsPerFile + map] = (ushort)(offset + 1 - mapStart);
                    offset += 1 + file.Start[offset];
                }
            }
        }

        offset += offset & 1;
        PlaceTables(_pairs, sides: 1, ref offset);
    }

    private static ReadOnlySpan<byte> WdlToMap => [1, 3, 0, 2, 0];

    private static ReadOnlySpan<byte> PliesFlagByWdl => [LossPliesFlag, 0, 0, 0, WinPliesFlag];

    public static DtzTable? TryOpen(string path, SyzygyMaterial material)
    {
        return TryOpen(path, file => new DtzTable(file, material));
    }

    public bool TryProbe(Position position, ulong key, int wdl, out int dtz)
    {
        Orient(position, key, out var flip, out var blackSide);
        Span<int> squares = stackalloc int[SyzygyEncoding.MaxPieces];
        var index = 0;
        var filled = 0;
        if (Material.HasPawns)
        {
            filled = FillLeadingPawns(position, _encodings[0], flip, squares);
            index = SyzygyEncoding.LeadingPawnFile(squares, Material.LeadingPawns);
        }

        var flags = _flags[index];
        if (((flags & StoresBlackToMoveFlag) != 0) != blackSide && !Material.IsSymmetric)
        {
            dtz = 0;
            return false;
        }

        var encoding = _encodings[index];
        FillRemainingSquares(position, encoding, flip, squares, filled);
        dtz = _pairs[index].Decompress(encoding.Encode(squares, Material));

        if ((flags & MappedFlag) != 0)
        {
            var mapIndex = _mapIndexes[index * MapsPerFile + WdlToMap[wdl + 2]] + dtz;
            dtz = (flags & WideMapFlag) != 0
                ? BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(_map + 2 * mapIndex, 2))
                : _map[mapIndex];
        }

        if ((flags & PliesFlagByWdl[wdl + 2]) == 0 || (wdl & 1) != 0)
        {
            dtz *= 2;
        }

        return true;
    }
}
