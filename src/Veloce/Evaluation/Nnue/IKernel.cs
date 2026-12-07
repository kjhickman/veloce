namespace Veloce.Evaluation.Nnue;

internal interface IKernel
{
    static abstract void Update(
        in HiddenLayer source,
        ref HiddenLayer target,
        in HiddenLayer firstRemoved,
        in HiddenLayer secondRemoved,
        in HiddenLayer firstAdded,
        in HiddenLayer secondAdded);

    static abstract int ScreluDot(in HiddenLayer hidden, in HiddenLayer weights);
}
