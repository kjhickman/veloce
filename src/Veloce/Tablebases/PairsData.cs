using System.Buffers.Binary;

namespace Veloce.Tablebases;

internal sealed unsafe class PairsData
{
    private const int ConstantHeaderSize = 2;
    private const int FixedHeaderSize = 12;
    private const int MaxSymbols = 4096;
    private const int NoRightSymbol = 0x0fff;
    private const int MaxCodeLength = 32;
    private const int MaxBlockSizeBits = 31;
    private const int MaxIndexBits = 31;

    private readonly byte* _file;
    private readonly int _constantValue;
    private readonly int _blockSizeBits;
    private readonly int _indexBits;
    private readonly int _minLength;
    private readonly byte* _lengthOffsets;
    private readonly byte* _symbolPatterns;
    private readonly byte[] _symbolLengths = [];
    private readonly ulong[] _lengthBases = [];
    private readonly long _indexTableSize;
    private readonly long _sizeTableSize;
    private readonly long _dataSize;
    private byte* _indexTable;
    private byte* _sizeTable;
    private byte* _data;

    private PairsData(MappedFile file, int constantValue)
    {
        _file = file.Start;
        _constantValue = constantValue;
    }

    private PairsData(MappedFile file, ref long offset, long tableSize)
    {
        _file = file.Start;
        var header = _file + offset;
        _blockSizeBits = header[1];
        _indexBits = header[2];
        var realBlockCount = ReadUInt32(header + 4);
        var blockCount = (long)realBlockCount + header[3];
        int maxLength = header[8];
        _minLength = header[9];
        var lengthCount = maxLength - _minLength + 1;
        if (_blockSizeBits > MaxBlockSizeBits
            || _indexBits is 0 or > MaxIndexBits
            || realBlockCount == 0
            || _minLength == 0
            || lengthCount <= 0
            || maxLength > MaxCodeLength)
        {
            throw new InvalidDataException("Corrupted tablebase compression header.");
        }

        RequireAvailable(file, offset, FixedHeaderSize + 2 * lengthCount);
        _lengthOffsets = header + 10;
        var symbolCount = ReadUInt16(header + 10 + 2 * lengthCount);
        if (symbolCount is 0 or >= MaxSymbols)
        {
            throw new InvalidDataException("Corrupted tablebase symbol table.");
        }

        var headerSize = FixedHeaderSize + 2 * lengthCount + 3 * symbolCount + (symbolCount & 1);
        RequireAvailable(file, offset, headerSize);
        _symbolPatterns = header + FixedHeaderSize + 2 * lengthCount;
        offset += headerSize;

        var indexCount = checked(tableSize + (1L << _indexBits) - 1) >> _indexBits;
        _indexTableSize = checked(6 * indexCount);
        _sizeTableSize = 2 * blockCount;
        _dataSize = (long)realBlockCount << _blockSizeBits;

        _symbolLengths = new byte[symbolCount];
        MeasureSymbols();

        _lengthBases = new ulong[lengthCount];
        for (var i = lengthCount - 2; i >= 0; i--)
        {
            _lengthBases[i] = (_lengthBases[i + 1] + ReadUInt16(_lengthOffsets + 2 * i) - ReadUInt16(_lengthOffsets + 2 * (i + 1))) / 2;
        }

        for (var i = 0; i < lengthCount; i++)
        {
            _lengthBases[i] <<= 64 - (_minLength + i);
        }
    }

    private enum SymbolState : byte
    {
        Unvisited,
        Visiting,
        Measured,
    }

    public static PairsData Read(MappedFile file, ref long offset, long tableSize, bool isWdl, out byte flags)
    {
        RequireAvailable(file, offset, FixedHeaderSize);
        var header = file.Start + offset;
        flags = header[0];
        if ((flags & 0x80) == 0)
        {
            return new PairsData(file, ref offset, tableSize);
        }

        offset += ConstantHeaderSize;
        return new PairsData(file, isWdl ? header[1] : 0);
    }

    public void PlaceIndexTable(ref long offset)
    {
        _indexTable = _file + offset;
        offset = checked(offset + _indexTableSize);
    }

    public void PlaceSizeTable(ref long offset)
    {
        _sizeTable = _file + offset;
        offset = checked(offset + _sizeTableSize);
    }

    public void PlaceData(ref long offset)
    {
        offset = checked(offset + 0x3f) & ~0x3fL;
        _data = _file + offset;
        offset = checked(offset + _dataSize);
    }

    public int Decompress(long index)
    {
        if (_indexBits == 0)
        {
            return _constantValue;
        }

        var indexEntry = _indexTable + 6 * (index >> _indexBits);
        var block = ReadUInt32(indexEntry);
        var literalIndex = (int)(index & ((1L << _indexBits) - 1)) - (1 << (_indexBits - 1)) + ReadUInt16(indexEntry + 4);

        if (literalIndex < 0)
        {
            while (literalIndex < 0)
            {
                literalIndex += BlockLength(--block) + 1;
            }
        }
        else
        {
            while (literalIndex > BlockLength(block))
            {
                literalIndex -= BlockLength(block++) + 1;
            }
        }

        var stream = _data + ((long)block << _blockSizeBits);
        var code = BinaryPrimitives.ReadUInt64BigEndian(new ReadOnlySpan<byte>(stream, 8));
        stream += 8;
        var consumedBits = 0;
        int symbol;

        while (true)
        {
            var length = _minLength;
            while (code < _lengthBases[length - _minLength])
            {
                length++;
            }

            symbol = ReadUInt16(_lengthOffsets + 2 * (length - _minLength))
                + (int)((code - _lengthBases[length - _minLength]) >> (64 - length));
            if (literalIndex < _symbolLengths[symbol] + 1)
            {
                break;
            }

            literalIndex -= _symbolLengths[symbol] + 1;
            code <<= length;
            consumedBits += length;
            if (consumedBits >= 32)
            {
                consumedBits -= 32;
                code |= (ulong)BinaryPrimitives.ReadUInt32BigEndian(new ReadOnlySpan<byte>(stream, 4)) << consumedBits;
                stream += 4;
            }
        }

        while (_symbolLengths[symbol] != 0)
        {
            var pattern = _symbolPatterns + 3 * symbol;
            var left = ((pattern[1] & 0x0f) << 8) | pattern[0];
            if (literalIndex < _symbolLengths[left] + 1)
            {
                symbol = left;
            }
            else
            {
                literalIndex -= _symbolLengths[left] + 1;
                symbol = (pattern[2] << 4) | (pattern[1] >> 4);
            }
        }

        var value = _symbolPatterns + 3 * symbol;
        return value[0] | ((value[1] & 0x0f) << 8);
    }

    private static void RequireAvailable(MappedFile file, long offset, long size)
    {
        if (size > file.Length - offset)
        {
            throw new InvalidDataException("Truncated tablebase file.");
        }
    }

    private void MeasureSymbols()
    {
        Span<SymbolState> states = stackalloc SymbolState[_symbolLengths.Length];
        Span<ushort> pending = stackalloc ushort[_symbolLengths.Length];
        for (var root = 0; root < states.Length; root++)
        {
            var pendingCount = 0;
            if (states[root] == SymbolState.Unvisited)
            {
                pending[pendingCount++] = (ushort)root;
            }

            while (pendingCount > 0)
            {
                var symbol = pending[pendingCount - 1];
                var pattern = _symbolPatterns + 3 * symbol;
                var right = (pattern[2] << 4) | (pattern[1] >> 4);
                if (right == NoRightSymbol)
                {
                    states[symbol] = SymbolState.Measured;
                    pendingCount--;
                    continue;
                }

                states[symbol] = SymbolState.Visiting;
                var left = ((pattern[1] & 0x0f) << 8) | pattern[0];
                if (left >= states.Length
                    || right >= states.Length
                    || states[left] == SymbolState.Visiting
                    || states[right] == SymbolState.Visiting)
                {
                    throw new InvalidDataException("Corrupted tablebase symbol table.");
                }

                if (states[left] == SymbolState.Unvisited)
                {
                    pending[pendingCount++] = (ushort)left;
                }
                else if (states[right] == SymbolState.Unvisited)
                {
                    pending[pendingCount++] = (ushort)right;
                }
                else
                {
                    _symbolLengths[symbol] = unchecked((byte)(_symbolLengths[left] + _symbolLengths[right] + 1));
                    states[symbol] = SymbolState.Measured;
                    pendingCount--;
                }
            }
        }
    }

    private int BlockLength(uint block) => ReadUInt16(_sizeTable + 2L * block);

    private static ushort ReadUInt16(byte* source) => BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(source, 2));

    private static uint ReadUInt32(byte* source) => BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(source, 4));
}
