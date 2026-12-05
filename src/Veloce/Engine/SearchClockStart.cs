using System.Diagnostics;

namespace Veloce.Engine;

public sealed class SearchClockStart : IDisposable
{
    private readonly CancellationTokenSource _started = new();
    private int _starting;
    private long _startedAt;

    public void Start() => Start(Stopwatch.GetTimestamp());

    internal void Start(long startedAt)
    {
        if (Interlocked.Exchange(ref _starting, 1) == 1)
        {
            return;
        }

        Volatile.Write(ref _startedAt, startedAt);
        _started.Cancel();
    }

    internal CancellationTokenRegistration Register(Action<long> onStarted) =>
        _started.Token.UnsafeRegister(_ => onStarted(Volatile.Read(ref _startedAt)), null);

    public void Dispose() => _started.Dispose();
}
