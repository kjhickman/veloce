using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Veloce.Evaluation.Nnue;

internal readonly struct Vector512Kernel : IKernel
{
    public static void UpdateRows(ref HiddenLayer layer, ReadOnlySpan<HiddenLayer> weights, ReadOnlySpan<int> removed, ReadOnlySpan<int> added)
    {
        var targets = Targets(ref layer);
        var features = MemoryMarshal.Cast<HiddenLayer, Vector512<short>>(weights);
        for (var i = 0; i < targets.Length; i++)
        {
            var sum = targets[i];
            foreach (var row in removed)
            {
                sum -= features[row * targets.Length + i];
            }

            foreach (var row in added)
            {
                sum += features[row * targets.Length + i];
            }

            targets[i] = sum;
        }
    }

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

    public static long ScreluDot(ReadOnlySpan<short> hidden, ReadOnlySpan<short> weights)
    {
        var values = MemoryMarshal.Cast<short, Vector512<short>>(hidden);
        var factors = MemoryMarshal.Cast<short, Vector512<short>>(weights);
        var max = Vector512.Create((short)Network.QA);
        var sum = Vector512<int>.Zero;
        for (var i = 0; i < values.Length; i++)
        {
            var clamped = Vector512.Clamp(values[i], Vector512<short>.Zero, max);
            var weighted = clamped * factors[i];
            sum += Avx512BW.IsSupported
                ? Avx512BW.MultiplyAddAdjacent(clamped, weighted)
                : Vector512.WidenLower(clamped) * Vector512.WidenLower(weighted)
                    + Vector512.WidenUpper(clamped) * Vector512.WidenUpper(weighted);
        }

        return Vector512.Sum(Vector512.WidenLower(sum) + Vector512.WidenUpper(sum));
    }

    private static ReadOnlySpan<Vector512<short>> Vectors(in HiddenLayer layer) =>
        MemoryMarshal.Cast<short, Vector512<short>>((ReadOnlySpan<short>)layer);

    private static Span<Vector512<short>> Targets(ref HiddenLayer layer) =>
        MemoryMarshal.Cast<short, Vector512<short>>((Span<short>)layer);
}
