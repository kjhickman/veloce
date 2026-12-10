namespace Veloce.Evaluation.Nnue;

internal interface IKernel
{
    static abstract void UpdateRows(ref HiddenLayer layer, ReadOnlySpan<HiddenLayer> weights, ReadOnlySpan<int> removed, ReadOnlySpan<int> added);

    static abstract void SubAdd(in Accumulator source, ref Accumulator target, FeatureRows removed, FeatureRows added);

    static abstract void SubSubAdd(
        in Accumulator source,
        ref Accumulator target,
        FeatureRows firstRemoved,
        FeatureRows secondRemoved,
        FeatureRows added);

    static abstract void SubSubAddAdd(
        in Accumulator source,
        ref Accumulator target,
        FeatureRows firstRemoved,
        FeatureRows secondRemoved,
        FeatureRows firstAdded,
        FeatureRows secondAdded);

    static abstract long ScreluDot(ReadOnlySpan<short> hidden, ReadOnlySpan<short> weights);
}
