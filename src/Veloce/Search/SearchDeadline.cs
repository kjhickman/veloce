using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Veloce.Search;

internal sealed class SearchDeadline : IDisposable
{
    internal const long NodeCheckInterval = 1024;
    private const long ClockPending = long.MinValue;

    private readonly CancellationTokenSource _stop;
    private readonly CancellationTokenRegistration _ponderHit;
    private readonly long? _nodeLimit;
    private readonly long _searchStart = Stopwatch.GetTimestamp();
    private readonly TimeSpan? _hardLimit;
    private readonly Lock _joinLock = new();
    private Negamax[] _workers = [];
    private long _rootTablebaseHits;
    private long _clockOrigin = ClockPending;

    public SearchDeadline(CancellationToken sessionStop, long? nodeLimit = null, TimeSpan? hardLimit = null, CancellationToken? ponderHit = null)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(sessionStop);
        Token = _stop.Token;
        _nodeLimit = nodeLimit;
        _hardLimit = hardLimit == Timeout.InfiniteTimeSpan ? null : hardLimit;
        if (ponderHit is { } hit)
        {
            _ponderHit = hit.UnsafeRegister(static deadline => ((SearchDeadline)deadline!).StartClockOnPonderHit(), this);
        }
        else
        {
            StartClock(_searchStart);
        }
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

    public long TablebaseHits
    {
        get
        {
            var hits = Volatile.Read(ref _rootTablebaseHits);
            foreach (var worker in Volatile.Read(ref _workers))
            {
                hits += worker.TablebaseHits;
            }

            return hits;
        }
    }

    public void CountRootTablebaseHits(int rootMoves) => Volatile.Write(ref _rootTablebaseHits, rootMoves);

    public void Join(Negamax worker)
    {
        lock (_joinLock)
        {
            Volatile.Write(ref _workers, [.. _workers, worker]);
        }
    }

    public bool HasSpent(TimeSpan budget)
    {
        var origin = Volatile.Read(ref _clockOrigin);
        return origin != ClockPending && Stopwatch.GetElapsedTime(origin) >= budget;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public long NextNodeCheck(long workerNodes)
    {
        if (_hardLimit is { } hardLimit && HasSpent(hardLimit))
        {
            Expire();
            Token.ThrowIfCancellationRequested();
        }

        if (_nodeLimit is not { } limit)
        {
            return _hardLimit is null ? long.MaxValue : workerNodes + NodeCheckInterval;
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

    public void Expire() => _stop.Cancel();

    public void Dispose()
    {
        _ponderHit.Dispose();
        _stop.Dispose();
    }

    private void StartClockOnPonderHit() => StartClock(origin: _searchStart);

    private void StartClock(long origin)
    {
        Volatile.Write(ref _clockOrigin, origin);
        if (_hardLimit <= TimeSpan.Zero)
        {
            Expire();
        }
    }
}
