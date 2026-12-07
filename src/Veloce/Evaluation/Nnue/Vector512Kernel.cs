using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Veloce.Evaluation.Nnue;

internal readonly struct Vector512Kernel : IKernel
{
    public static void Update(
        in HiddenLayer source,
        ref HiddenLayer target,
        in HiddenLayer firstRemoved,
        in HiddenLayer secondRemoved,
        in HiddenLayer firstAdded,
        in HiddenLayer secondAdded)
    {
        var sources = Vectors(source);
        var removed0 = Vectors(firstRemoved);
        var removed1 = Vectors(secondRemoved);
        var added0 = Vectors(firstAdded);
        var added1 = Vectors(secondAdded);
        var targets = MemoryMarshal.Cast<short, Vector512<short>>((Span<short>)target);
        for (var i = 0; i < targets.Length; i++)
        {
            targets[i] = sources[i] - removed0[i] - removed1[i] + added0[i] + added1[i];
        }
    }

    public static int ScreluDot(in HiddenLayer hidden, in HiddenLayer weights)
    {
        var values = Vectors(hidden);
        var factors = Vectors(weights);
        var max = Vector512.Create((short)Network.QA);
        var sum = Vector512<int>.Zero;
        for (var i = 0; i < values.Length; i++)
        {
            var clamped = Vector512.Clamp(values[i], Vector512<short>.Zero, max);
            var weighted = clamped * factors[i];
            sum += Vector512.WidenLower(clamped) * Vector512.WidenLower(weighted)
                + Vector512.WidenUpper(clamped) * Vector512.WidenUpper(weighted);
        }

        return Vector512.Sum(sum);
    }

    private static ReadOnlySpan<Vector512<short>> Vectors(in HiddenLayer layer) =>
        MemoryMarshal.Cast<short, Vector512<short>>((ReadOnlySpan<short>)layer);
}
