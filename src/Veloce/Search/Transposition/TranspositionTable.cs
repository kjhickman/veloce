namespace Veloce.Search.Transposition;

internal sealed class TranspositionTable
{
    private const int EntriesPerBucket = 2;
    private const int EntrySizeBytes = 16;
    private const int BucketSizeBytes = EntriesPerBucket * EntrySizeBytes;
    private const int DefaultMegabytes = 16;
    private const int MaxBucketCount = 1 << 29;
    private const int GenerationMask = 0x3F;
    private const int SameKeyPriority = int.MinValue;
    private const int EmptyPriority = SameKeyPriority + 1;
    private const int StalePriority = EmptyPriority + 1;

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
        var startIndex = GetBucketStartIndex(key);
        var replaceIndex = startIndex;
        var replacePriority = int.MaxValue;
        for (var index = startIndex; index < startIndex + EntriesPerBucket; index++)
        {
            var priority = ReplacementPriority(ReadEntry(index), key);
            if (priority < replacePriority)
            {
                replacePriority = priority;
                replaceIndex = index;
            }
        }

        if (depth < replacePriority)
        {
            return;
        }

        var entry = new TranspositionEntry(key, score, move, depth, bound, _generation);
        Volatile.Write(ref _packedEntries[replaceIndex], (long)entry.Packed);
        Volatile.Write(ref _keysXorPacked[replaceIndex], (long)(key ^ entry.Packed));
    }

    private int ReplacementPriority(TranspositionEntry existing, ulong key) => existing switch
    {
        _ when existing.Key == key => SameKeyPriority,
        { IsEmpty: true } => EmptyPriority,
        _ when existing.Generation != _generation => StalePriority,
        _ => existing.Depth,
    };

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
