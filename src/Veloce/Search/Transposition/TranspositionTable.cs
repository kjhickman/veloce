namespace Veloce.Search.Transposition;

internal sealed class TranspositionTable
{
    private const int EntriesPerBucket = 2;
    private const int EntrySizeBytes = 16;
    private const int BucketSizeBytes = EntriesPerBucket * EntrySizeBytes;
    private const int DefaultMegabytes = 16;
    private const int MaxBucketCount = 1 << 29;
    private const int GenerationMask = 0x3F;
    private const int ReplacementAgePenalty = 8;

    private long[] _keysXorPacked = [];
    private long[] _packedEntries = [];
    private int _mask;
    private byte _generation;

    public TranspositionTable()
    {
        Resize(DefaultMegabytes);
    }

    public void Resize(int megabytes)
    {
        var bytes = Math.Max(1, megabytes) * 1024L * 1024L;
        var bucketCount = PreviousPowerOfTwo(Math.Max(1, bytes / BucketSizeBytes));
        var entryCount = bucketCount * EntriesPerBucket;

        _keysXorPacked = new long[entryCount];
        _packedEntries = new long[entryCount];
        _mask = bucketCount - 1;
        _generation = 0;
    }

    public void Clear()
    {
        Array.Clear(_keysXorPacked);
        Array.Clear(_packedEntries);
        _generation = 0;
    }

    public int HashFull
    {
        get
        {
            var sampleCount = Math.Min(1000, _keysXorPacked.Length);
            if (sampleCount == 0)
            {
                return 0;
            }

            var used = 0;
            for (var i = 0; i < sampleCount; i++)
            {
                var entry = ReadEntry(i);
                if (!entry.IsEmpty && entry.Generation == _generation)
                {
                    used++;
                }
            }

            return used * 1000 / sampleCount;
        }
    }

    public void NewSearch()
    {
        _generation = (byte)((_generation + 1) & GenerationMask);
    }

    public bool TryGet(ulong key, out TranspositionEntry entry)
    {
        var startIndex = GetBucketStartIndex(key);
        for (var i = 0; i < EntriesPerBucket; i++)
        {
            entry = ReadEntry(startIndex + i);
            if (entry.Key == key)
            {
                return true;
            }
        }

        entry = default;
        return false;
    }

    public void Store(ulong key, int score, CompactMove move, int depth, TranspositionBound bound)
    {
        var index = FindReplacementIndex(key, depth);
        if (index < 0)
        {
            return;
        }

        var entry = new TranspositionEntry(key, score, move, depth, bound, _generation);
        Volatile.Write(ref _packedEntries[index], (long)entry.Packed);
        Volatile.Write(ref _keysXorPacked[index], (long)(key ^ entry.Packed));
    }

    private int FindReplacementIndex(ulong key, int depth)
    {
        var startIndex = GetBucketStartIndex(key);

        var index = FindMatchingKeyIndex(startIndex, key);
        if (index >= 0)
        {
            return index;
        }

        index = FindEmptyIndex(startIndex);
        if (index >= 0)
        {
            return index;
        }

        index = FindStaleIndex(startIndex);
        if (index >= 0)
        {
            return index;
        }

        var (replaceIndex, replacePriority) = FindLowestPriorityIndex(startIndex);
        return depth >= replacePriority ? replaceIndex : -1;
    }

    private int FindMatchingKeyIndex(int startIndex, ulong key)
    {
        for (var i = 0; i < EntriesPerBucket; i++)
        {
            var index = startIndex + i;
            if (ReadEntry(index).Key == key)
            {
                return index;
            }
        }

        return -1;
    }

    private int FindEmptyIndex(int startIndex)
    {
        for (var i = 0; i < EntriesPerBucket; i++)
        {
            var index = startIndex + i;
            if (ReadEntry(index).IsEmpty)
            {
                return index;
            }
        }

        return -1;
    }

    private int FindStaleIndex(int startIndex)
    {
        for (var i = 0; i < EntriesPerBucket; i++)
        {
            var index = startIndex + i;
            var existing = ReadEntry(index);
            if (existing.Generation != _generation)
            {
                return index;
            }
        }

        return -1;
    }

    private (int Index, int Priority) FindLowestPriorityIndex(int startIndex)
    {
        var replaceIndex = startIndex;
        var replacePriority = int.MaxValue;

        for (var i = 0; i < EntriesPerBucket; i++)
        {
            var index = startIndex + i;
            var existing = ReadEntry(index);

            var priority = existing.Depth - (RelativeAge(existing.Generation) * ReplacementAgePenalty);
            if (priority < replacePriority)
            {
                replacePriority = priority;
                replaceIndex = index;
            }
        }

        return (replaceIndex, replacePriority);
    }

    private TranspositionEntry ReadEntry(int index)
    {
        var packed = (ulong)Volatile.Read(ref _packedEntries[index]);
        var keyXorPacked = (ulong)Volatile.Read(ref _keysXorPacked[index]);
        return new TranspositionEntry(keyXorPacked ^ packed, packed);
    }

    private int GetBucketStartIndex(ulong key)
    {
        return ((int)key & _mask) * EntriesPerBucket;
    }

    private int RelativeAge(byte generation)
    {
        return (_generation - generation) & GenerationMask;
    }

    private static int PreviousPowerOfTwo(long value)
    {
        var result = 1;
        while ((long)result << 1 <= value && result < MaxBucketCount)
        {
            result <<= 1;
        }

        return result;
    }
}
