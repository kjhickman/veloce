using System.Diagnostics;
using Veloce.Engine;

namespace Veloce.Search;

internal sealed class SearchDeadline : IDisposable
{
    private static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly CancellationTokenSource _stop;
    private CancellationTokenRegistration _clockStarted;
    private long _softLimitTimestamp = long.MaxValue;

    public SearchDeadline(CancellationToken sessionStop)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(sessionStop);
        Token = _stop.Token;
    }

    public CancellationToken Token { get; }

    public bool AllowsNewDepth => Stopwatch.GetTimestamp() < Volatile.Read(ref _softLimitTimestamp);

    public void ArmWhenStarted(SearchClockStart clockStart, TimeBudget budget)
    {
        _clockStarted = clockStart.Register(startedAt => Arm(budget, startedAt));
    }

    public void Arm(TimeBudget budget, long? startedAt = null)
    {
        Volatile.Write(ref _softLimitTimestamp, GetSoftLimitTimestamp(budget.Soft, startedAt));

        var hard = budget.Hard;
        var remaining = startedAt is { } start ? hard - Stopwatch.GetElapsedTime(start) : hard;
        if (hard == Timeout.InfiniteTimeSpan)
        {
            _stop.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        else if (remaining <= TimeSpan.Zero)
        {
            Expire();
        }
        else
        {
            _stop.CancelAfter(TimeSpan.FromTicks(Math.Min(remaining.Ticks, MaxTimerDelay.Ticks)));
        }
    }

    public void Expire() => _stop.Cancel();

    public void Dispose()
    {
        _clockStarted.Dispose();
        _stop.Dispose();
    }

    private static long GetSoftLimitTimestamp(TimeSpan soft, long? startedAt)
    {
        if (soft == Timeout.InfiniteTimeSpan)
        {
            return long.MaxValue;
        }

        var start = startedAt ?? Stopwatch.GetTimestamp();
        if (soft <= TimeSpan.Zero)
        {
            return start;
        }

        var delay = (Int128)soft.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;
        return (long)Int128.Min(start + delay, long.MaxValue);
    }
}
