using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Veloce.Evaluation.Nnue;

internal readonly struct Vector128Kernel : IKernel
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
        var targets = MemoryMarshal.Cast<short, Vector128<short>>((Span<short>)target);
        for (var i = 0; i < targets.Length; i++)
        {
            targets[i] = sources[i] - removed0[i] - removed1[i] + added0[i] + added1[i];
        }
    }

    public static int ScreluDot(in HiddenLayer hidden, in HiddenLayer weights)
    {
        var values = Vectors(hidden);
        var factors = Vectors(weights);
        var max = Vector128.Create((short)Network.QA);
        var sum = Vector128<int>.Zero;
        for (var i = 0; i < values.Length; i++)
        {
            var clamped = Vector128.Clamp(values[i], Vector128<short>.Zero, max);
            var weighted = clamped * factors[i];
            sum += Vector128.WidenLower(clamped) * Vector128.WidenLower(weighted)
                + Vector128.WidenUpper(clamped) * Vector128.WidenUpper(weighted);
        }

        return Vector128.Sum(sum);
    }

    private static ReadOnlySpan<Vector128<short>> Vectors(in HiddenLayer layer) =>
        MemoryMarshal.Cast<short, Vector128<short>>((ReadOnlySpan<short>)layer);
}
