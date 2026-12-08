using System.Runtime.Intrinsics;

namespace Veloce.Evaluation.Nnue;

internal readonly struct PlatformKernel : IKernel
{
    public static void SubAdd(in Accumulator source, ref Accumulator target, FeatureRows removed, FeatureRows added)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512Kernel.SubAdd(source, ref target, removed, added);
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            Vector256Kernel.SubAdd(source, ref target, removed, added);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128Kernel.SubAdd(source, ref target, removed, added);
        }
        else
        {
            ScalarKernel.SubAdd(source, ref target, removed, added);
        }
    }

    public static void SubSubAdd(
        in Accumulator source,
        ref Accumulator target,
        FeatureRows firstRemoved,
        FeatureRows secondRemoved,
        FeatureRows added)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512Kernel.SubSubAdd(source, ref target, firstRemoved, secondRemoved, added);
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            Vector256Kernel.SubSubAdd(source, ref target, firstRemoved, secondRemoved, added);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128Kernel.SubSubAdd(source, ref target, firstRemoved, secondRemoved, added);
        }
        else
        {
            ScalarKernel.SubSubAdd(source, ref target, firstRemoved, secondRemoved, added);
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
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512Kernel.SubSubAddAdd(source, ref target, firstRemoved, secondRemoved, firstAdded, secondAdded);
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            Vector256Kernel.SubSubAddAdd(source, ref target, firstRemoved, secondRemoved, firstAdded, secondAdded);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128Kernel.SubSubAddAdd(source, ref target, firstRemoved, secondRemoved, firstAdded, secondAdded);
        }
        else
        {
            ScalarKernel.SubSubAddAdd(source, ref target, firstRemoved, secondRemoved, firstAdded, secondAdded);
        }
    }

    public static int ScreluDot(in HiddenLayer hidden, in HiddenLayer weights)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            return Vector512Kernel.ScreluDot(hidden, weights);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            return Vector256Kernel.ScreluDot(hidden, weights);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            return Vector128Kernel.ScreluDot(hidden, weights);
        }

        return ScalarKernel.ScreluDot(hidden, weights);
    }
}
