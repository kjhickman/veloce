using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Veloce.Search;

internal sealed class SearchDeadline : IDisposable
{
    internal const long NodeCheckInterval = 1024;

    private readonly CancellationTokenSource _stop;
    private readonly long? _nodeLimit;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();
    private readonly TimeSpan? _hardLimit;
    private readonly Lock _joinLock = new();
    private Negamax[] _workers = [];
    private long _rootTablebaseHits;

    public SearchDeadline(CancellationToken sessionStop, long? nodeLimit = null, TimeSpan? hardLimit = null)
    {
        _stop = CancellationTokenSource.CreateLinkedTokenSource(sessionStop);
        Token = _stop.Token;
        _nodeLimit = nodeLimit;
        _hardLimit = hardLimit == Timeout.InfiniteTimeSpan ? null : hardLimit;
        if (_hardLimit <= TimeSpan.Zero)
        {
            Expire();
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    public long NextNodeCheck(long workerNodes)
    {
        if (_hardLimit is { } hardLimit && Stopwatch.GetElapsedTime(_startTimestamp) >= hardLimit)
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

    public void Dispose() => _stop.Dispose();
}
