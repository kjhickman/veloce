namespace Veloce.Evaluation.Nnue;

internal readonly struct ScalarKernel : IKernel
{
    public static void SubAdd(in Accumulator source, ref Accumulator target, FeatureRows removed, FeatureRows added)
    {
        for (var i = 0; i < Network.HiddenSize; i++)
        {
            target.White[i] = (short)(source.White[i] - removed.White[i] + added.White[i]);
            target.Black[i] = (short)(source.Black[i] - removed.Black[i] + added.Black[i]);
        }
    }

    public static void SubSubAdd(
        in Accumulator source,
        ref Accumulator target,
        FeatureRows firstRemoved,
        FeatureRows secondRemoved,
        FeatureRows added)
    {
        for (var i = 0; i < Network.HiddenSize; i++)
        {
            target.White[i] = (short)(source.White[i] - firstRemoved.White[i] - secondRemoved.White[i] + added.White[i]);
            target.Black[i] = (short)(source.Black[i] - firstRemoved.Black[i] - secondRemoved.Black[i] + added.Black[i]);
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
        for (var i = 0; i < Network.HiddenSize; i++)
        {
            target.White[i] = (short)(source.White[i] - firstRemoved.White[i] - secondRemoved.White[i]
                + firstAdded.White[i] + secondAdded.White[i]);
            target.Black[i] = (short)(source.Black[i] - firstRemoved.Black[i] - secondRemoved.Black[i]
                + firstAdded.Black[i] + secondAdded.Black[i]);
        }
    }

    public static int ScreluDot(in HiddenLayer hidden, in HiddenLayer weights)
    {
        var sum = 0;
        for (var i = 0; i < Network.HiddenSize; i++)
        {
            var clamped = Math.Clamp((int)hidden[i], 0, Network.QA);
            sum += clamped * clamped * weights[i];
        }

        return sum;
    }
}
