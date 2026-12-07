namespace Veloce.Evaluation.Nnue;

internal readonly struct ScalarKernel : IKernel
{
    public static void Update(
        in HiddenLayer source,
        ref HiddenLayer target,
        in HiddenLayer firstRemoved,
        in HiddenLayer secondRemoved,
        in HiddenLayer firstAdded,
        in HiddenLayer secondAdded)
    {
        for (var i = 0; i < Network.HiddenSize; i++)
        {
            target[i] = (short)(source[i] - firstRemoved[i] - secondRemoved[i] + firstAdded[i] + secondAdded[i]);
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
