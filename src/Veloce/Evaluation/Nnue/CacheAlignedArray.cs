using System.Runtime.InteropServices;

namespace Veloce.Evaluation.Nnue;

internal readonly struct CacheAlignedArray<T>
    where T : unmanaged
{
    private const int CacheLineSize = 64;

    private readonly byte[] _bytes;
    private readonly int _offset;

    public unsafe CacheAlignedArray(int length)
    {
        _bytes = GC.AllocateArray<byte>(length * sizeof(T) + CacheLineSize - 1, pinned: true);
        fixed (byte* start = _bytes)
        {
            _offset = (int)(-(nint)start & (CacheLineSize - 1));
        }
    }

    public ref T this[int index] => ref AsSpan()[index];

    public Span<T> AsSpan() => MemoryMarshal.Cast<byte, T>(_bytes.AsSpan(_offset, _bytes.Length - (CacheLineSize - 1)));
}
