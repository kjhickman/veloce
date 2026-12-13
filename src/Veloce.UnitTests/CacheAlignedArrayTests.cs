using System.Runtime.CompilerServices;
using Veloce.Evaluation.Nnue;

namespace Veloce.UnitTests;

public class CacheAlignedArrayTests
{
    [Test]
    [Arguments(1)]
    [Arguments(3)]
    [Arguments(137)]
    public async Task Indexer_StartsEveryAccumulatorOnACacheLine(int length)
    {
        var accumulators = new CacheAlignedArray<Accumulator>(length);

        var misaligned = Enumerable.Range(0, length).Count(index => Address(ref accumulators[index]) % 64 != 0);

        await Assert.That(misaligned).IsEqualTo(0);
    }

    private static nint Address(ref Accumulator accumulator) =>
        Unsafe.ByteOffset(ref Unsafe.NullRef<byte>(), ref Unsafe.As<Accumulator, byte>(ref accumulator));
}
