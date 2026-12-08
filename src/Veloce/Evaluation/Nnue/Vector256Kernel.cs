using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Veloce.Evaluation.Nnue;

internal readonly struct Vector256Kernel : IKernel
{
    public static void SubAdd(in Accumulator source, ref Accumulator target, FeatureRows removed, FeatureRows added)
    {
        var whiteSources = Vectors(source.White);
        var blackSources = Vectors(source.Black);
        var whiteRemoved = Vectors(removed.White);
        var blackRemoved = Vectors(removed.Black);
        var whiteAdded = Vectors(added.White);
        var blackAdded = Vectors(added.Black);
        var whiteTargets = Targets(ref target.White);
        var blackTargets = Targets(ref target.Black);
        for (var i = 0; i < whiteTargets.Length; i++)
        {
            whiteTargets[i] = whiteSources[i] - whiteRemoved[i] + whiteAdded[i];
            blackTargets[i] = blackSources[i] - blackRemoved[i] + blackAdded[i];
        }
    }

    public static void SubSubAdd(
        in Accumulator source,
        ref Accumulator target,
        FeatureRows firstRemoved,
        FeatureRows secondRemoved,
        FeatureRows added)
    {
        var whiteSources = Vectors(source.White);
        var blackSources = Vectors(source.Black);
        var whiteRemoved0 = Vectors(firstRemoved.White);
        var blackRemoved0 = Vectors(firstRemoved.Black);
        var whiteRemoved1 = Vectors(secondRemoved.White);
        var blackRemoved1 = Vectors(secondRemoved.Black);
        var whiteAdded = Vectors(added.White);
        var blackAdded = Vectors(added.Black);
        var whiteTargets = Targets(ref target.White);
        var blackTargets = Targets(ref target.Black);
        for (var i = 0; i < whiteTargets.Length; i++)
        {
            whiteTargets[i] = whiteSources[i] - whiteRemoved0[i] - whiteRemoved1[i] + whiteAdded[i];
            blackTargets[i] = blackSources[i] - blackRemoved0[i] - blackRemoved1[i] + blackAdded[i];
        }
    }

    public static void SubSubAddAdd(
        in Accumulator source,
        ref Accumulator target,
        FeatureRows firstRemoved,
        FeatureRows secondRemoved,
        FeatureRows firstAdded,
        FeatureRows secondAdded)
    {
        var whiteSources = Vectors(source.White);
        var blackSources = Vectors(source.Black);
        var whiteRemoved0 = Vectors(firstRemoved.White);
        var blackRemoved0 = Vectors(firstRemoved.Black);
        var whiteRemoved1 = Vectors(secondRemoved.White);
        var blackRemoved1 = Vectors(secondRemoved.Black);
        var whiteAdded0 = Vectors(firstAdded.White);
        var blackAdded0 = Vectors(firstAdded.Black);
        var whiteAdded1 = Vectors(secondAdded.White);
        var blackAdded1 = Vectors(secondAdded.Black);
        var whiteTargets = Targets(ref target.White);
        var blackTargets = Targets(ref target.Black);
        for (var i = 0; i < whiteTargets.Length; i++)
        {
            whiteTargets[i] = whiteSources[i] - whiteRemoved0[i] - whiteRemoved1[i] + whiteAdded0[i] + whiteAdded1[i];
            blackTargets[i] = blackSources[i] - blackRemoved0[i] - blackRemoved1[i] + blackAdded0[i] + blackAdded1[i];
        }
    }

    public static int ScreluDot(in HiddenLayer hidden, in HiddenLayer weights)
    {
        var values = Vectors(hidden);
        var factors = Vectors(weights);
        var max = Vector256.Create((short)Network.QA);
        var sum = Vector256<int>.Zero;
        for (var i = 0; i < values.Length; i++)
        {
            var clamped = Vector256.Clamp(values[i], Vector256<short>.Zero, max);
            var weighted = clamped * factors[i];
            sum += Vector256.WidenLower(clamped) * Vector256.WidenLower(weighted)
                + Vector256.WidenUpper(clamped) * Vector256.WidenUpper(weighted);
        }

        return Vector256.Sum(sum);
    }

    private static ReadOnlySpan<Vector256<short>> Vectors(in HiddenLayer layer) =>
        MemoryMarshal.Cast<short, Vector256<short>>((ReadOnlySpan<short>)layer);

    private static Span<Vector256<short>> Targets(ref HiddenLayer layer) =>
        MemoryMarshal.Cast<short, Vector256<short>>((Span<short>)layer);
}
