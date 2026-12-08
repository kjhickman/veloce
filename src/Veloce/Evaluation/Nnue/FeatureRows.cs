namespace Veloce.Evaluation.Nnue;

internal readonly ref struct FeatureRows
{
    public readonly ref readonly HiddenLayer White;
    public readonly ref readonly HiddenLayer Black;

    public FeatureRows(ref readonly HiddenLayer white, ref readonly HiddenLayer black)
    {
        White = ref white;
        Black = ref black;
    }
}
