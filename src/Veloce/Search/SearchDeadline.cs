using System.Diagnostics;
using Veloce.Engine;

namespace Veloce.Search;

internal sealed class SearchDeadline : IDisposable
{
    private static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly CancellationTokenSource _stop;
    private long _softLimitTimestamp = long.MaxValue;

    public SearchDeadline(CancellationToken sessionStop)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(sessionStop);
        Token = _stop.Token;
    }

    public CancellationToken Token { get; }

    public bool AllowsNewDepth => Stopwatch.GetTimestamp() < Volatile.Read(ref _softLimitTimestamp);

    public void Arm(TimeBudget budget)
    {
        Volatile.Write(ref _softLimitTimestamp, GetSoftLimitTimestamp(budget.Soft));

        var hard = budget.Hard;
        if (hard == Timeout.InfiniteTimeSpan)
        {
            _stop.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        else if (hard <= TimeSpan.Zero)
        {
            Expire();
        }
        else
        {
            _stop.CancelAfter(TimeSpan.FromTicks(Math.Min(hard.Ticks, MaxTimerDelay.Ticks)));
        }
    }

    public void Expire() => _stop.Cancel();

    public void Dispose() => _stop.Dispose();

    private static long GetSoftLimitTimestamp(TimeSpan soft)
    {
        if (soft == Timeout.InfiniteTimeSpan)
        {
            return long.MaxValue;
        }

        var now = Stopwatch.GetTimestamp();
        if (soft <= TimeSpan.Zero)
        {
            return now;
        }

        var delay = (Int128)soft.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;
        return (long)Int128.Min(now + delay, long.MaxValue);
    }
}
