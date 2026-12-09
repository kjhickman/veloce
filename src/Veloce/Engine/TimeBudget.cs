namespace Veloce.Engine;

public abstract record TimeBudget
{
    private TimeBudget() { }

    public abstract TimeSpan Hard { get; }

    public sealed record Fixed(TimeSpan Time) : TimeBudget
    {
        public override TimeSpan Hard => Time;
    }

    public sealed record Clock(TimeSpan Soft, TimeSpan Hard) : TimeBudget
    {
        public TimeSpan Soft { get; } = Soft >= TimeSpan.Zero ? Soft : throw new ArgumentOutOfRangeException(nameof(Soft), Soft, "Soft limit must not be negative.");

        public override TimeSpan Hard { get; } = Hard;
    }
}
