namespace Veloce.Engine;

public abstract record TimeBudget
{
    private const long MaxTimeSpanMilliseconds = long.MaxValue / TimeSpan.TicksPerMillisecond;

    private TimeBudget() { }

    public abstract TimeSpan Hard { get; }

    private static TimeSpan ToTimeSpan(long milliseconds)
    {
        return TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, 0L, MaxTimeSpanMilliseconds));
    }

    public sealed record Fixed(TimeSpan Time) : TimeBudget
    {
        public override TimeSpan Hard => Time;

        public static Fixed FromMilliseconds(long milliseconds)
        {
            return new Fixed(ToTimeSpan(milliseconds));
        }
    }

    public sealed record Clock(TimeSpan Soft, TimeSpan Hard) : TimeBudget
    {
        private const int DefaultMovesToGo = 20;

        public TimeSpan Soft { get; } = Soft >= TimeSpan.Zero ? Soft : throw new ArgumentOutOfRangeException(nameof(Soft), Soft, "Soft limit must not be negative.");

        public override TimeSpan Hard { get; } = Hard;

        public static Clock Allocate(long remainingMilliseconds, long incrementMilliseconds, int? movesToGo, int moveOverheadMilliseconds, bool ponder = false)
        {
            var remaining = Math.Max(0L, remainingMilliseconds);
            var increment = Math.Max(0L, incrementMilliseconds);
            var moveOverhead = Math.Max(0, moveOverheadMilliseconds);
            var available = Math.Max(0L, remaining - moveOverhead);
            var reserve = Math.Min(1000L, available / 20);
            var usable = Math.Max(1L, available - reserve);
            var baseTime = usable / Math.Max(1, movesToGo ?? DefaultMovesToGo);
            var timeWithIncrement = baseTime + (Int128)increment * 3 / 4;
            if (ponder)
            {
                timeWithIncrement += timeWithIncrement / 4;
            }

            var hard = ToTimeSpan((long)Int128.Clamp(timeWithIncrement, 1, usable));
            return new Clock(TimeSpan.FromTicks(hard.Ticks / 2), hard);
        }
    }
}
