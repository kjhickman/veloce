using System.Runtime.Intrinsics;

namespace Veloce.Evaluation.Nnue;

internal readonly struct PlatformKernel : IKernel
{
    public static void Update(
        in HiddenLayer source,
        ref HiddenLayer target,
        in HiddenLayer firstRemoved,
        in HiddenLayer secondRemoved,
        in HiddenLayer firstAdded,
        in HiddenLayer secondAdded)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512Kernel.Update(source, ref target, firstRemoved, secondRemoved, firstAdded, secondAdded);
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            Vector256Kernel.Update(source, ref target, firstRemoved, secondRemoved, firstAdded, secondAdded);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128Kernel.Update(source, ref target, firstRemoved, secondRemoved, firstAdded, secondAdded);
        }
        else
        {
            ScalarKernel.Update(source, ref target, firstRemoved, secondRemoved, firstAdded, secondAdded);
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
