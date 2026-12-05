namespace Veloce.Engine;

public sealed record TimeBudget(TimeSpan Soft, TimeSpan Hard)
{
    public static TimeBudget Fixed(TimeSpan time) => new(time, time);
}
