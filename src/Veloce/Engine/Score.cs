namespace Veloce.Engine;

public readonly record struct Score(int Value, ScoreBound Bound = ScoreBound.Exact)
{
    internal const int Mate = 100_000;
    internal const int MateThreshold = Mate - 1_000;

    public int? MateIn => Value switch
    {
        > MateThreshold => (Mate - Value + 1) / 2,
        < -MateThreshold => -((Mate + Value + 1) / 2),
        _ => null,
    };
}
