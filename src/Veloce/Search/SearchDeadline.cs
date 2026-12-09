using System.Diagnostics;
using System.Runtime.CompilerServices;
using Veloce.Engine;

namespace Veloce.Search;

internal sealed class SearchDeadline : IDisposable
{
    internal const long NodeCheckInterval = 1024;

    private static readonly TimeSpan MaxTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly CancellationTokenSource _stop;
    private readonly long? _nodeLimit;
    private readonly Lock _joinLock = new();
    private Negamax[] _workers = [];
    private long _softLimitTimestamp = long.MaxValue;

    public SearchDeadline(CancellationToken sessionStop, long? nodeLimit = null)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(sessionStop);
        Token = _stop.Token;
        _nodeLimit = nodeLimit;
    }

    public CancellationToken Token { get; }

    public long Nodes
    {
        get
        {
            var nodes = 0L;
            foreach (var worker in Volatile.Read(ref _workers))
            {
                nodes += worker.Nodes;
            }

            return nodes;
        }
    }

    public void Join(Negamax worker)
    {
        lock (_joinLock)
        {
            Volatile.Write(ref _workers, [.. _workers, worker]);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public long NextNodeCheck(long workerNodes)
    {
        if (_nodeLimit is not { } limit)
        {
            return long.MaxValue;
        }

        var workers = Volatile.Read(ref _workers);
        var remaining = limit - Nodes;
        if (remaining <= 0)
        {
            Expire();
            Token.ThrowIfCancellationRequested();
        }

        return workerNodes + Math.Clamp(remaining / workers.Length, 1, NodeCheckInterval);
    }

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
