using System.Diagnostics;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;

namespace Veloce.Runner.UnitTests;

internal sealed class RunnerFixture : IDisposable
{
    public RunnerFixture()
    {
        Root = Directory.CreateDirectory(Path.Combine(FindRepositoryRoot(), "artifacts", "runner-tests", Guid.NewGuid().ToString("N"))).FullName;
    }

    public static string FindRepositoryRoot()
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(repo.FullName, "Veloce.slnx")))
            repo = repo.Parent ?? throw new InvalidOperationException("Cannot locate the test repository.");

        return repo.FullName;
    }

    public string Root { get; }
    public void Dispose() => Directory.Delete(Root, recursive: true);

    public static string Write(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public static readonly ChildExit Success = new(0, null, false);

    public static readonly string RosterJson = """
        {
          "schemaVersion": 1,
          "ccrl": { "list": "40/15", "snapshot": "2024-11-16" },
          "engines": [
            {
              "id": "first", "pgnName": "First, Rated", "elo": 1800, "uncertainty": 20, "supportsThreads": true,
              "uciOptions": { "Own Book": "book with spaces.bin", "Threads": "2" },
              "source": { "repo": "https://example.test/first", "tag": "v1", "commit": "1111111111111111111111111111111111111111", "license": "MIT" }
            },
            {
              "id": "second", "pgnName": "Second Rated", "elo": 2100, "uncertainty": 30, "supportsThreads": true, "supportsHash": true,
              "source": { "repo": "https://example.test/second", "tag": "v1", "commit": "2222222222222222222222222222222222222222", "license": "MIT" }
            },
            {
              "id": "disabled", "pgnName": "Disabled", "elo": 2600, "enabled": false,
              "source": { "repo": "https://example.test/disabled", "tag": "v1", "commit": "3333333333333333333333333333333333333333", "license": "MIT" }
            }
          ]
        }
        """;

    public static MatchSchedule Schedule(int threads = 1) => new(TimeControl.Parse("5+0.05"), 100, threads, 2, 16);

    public static OpeningBook Book(string? sha256 = null) => new OpeningBook.Pgn("8moves_v3.pgn", sha256 ?? new string('a', 64), 16);

    public static MatchPlan.Gauntlet Gauntlet(OpeningBook book, int threads = 1, AnchorMode mode = AnchorMode.Fixed) =>
        new(Schedule(threads), book, OpponentRoster.ParseJson(RosterJson).Select(new RosterSelection(anchorMode: mode), threads), mode);

    public static void WriteMatch(EvidenceFiles files, string reason, string termination = "normal", int concurrency = 2)
    {
        File.WriteAllText(files.Pgn, $"[Event \"Tournament\"]\n[Termination \"{termination}\"]\n\n1. e4 1-0\n");
        File.WriteAllText(files.Events, $$"""
            {"event":"tournament_started","concurrency":{{concurrency}}}
            {"event":"tournament_finished","reason":"{{reason}}"}
            """);
    }

    public static void WriteFixedMatch(EvidenceFiles files, OpeningBook book, int rounds, string reason = "completed", int concurrency = 2)
    {
        var games = 2 * rounds;
        File.WriteAllText(files.Pgn, string.Concat(Enumerable.Repeat("[Event \"Tournament\"]\n[Termination \"normal\"]\n\n1. e4 1/2-1/2\n\n", games)));
        File.WriteAllText(files.Events, $$"""
            {"event":"tournament_started","concurrency":{{concurrency}}}
            {"event":"tournament_finished","reason":"{{reason}}"}
            """);
        File.WriteAllText(files.FastchessLog, $"""
            Results of candidate vs baseline (5+0.05, 1t, 16MB, {book.File}):
            Elo: 0.00 +/- 0.00, nElo: 0.00 +/- 0.00
            Games: {games}, Wins: 0, Losses: 0, Draws: {games}, Points: {rounds}.0 (50.00 %)
            Ptnml(0-2): [0, 0, {rounds}, 0, 0], WL/DD Ratio: nan

            """);
    }

    public static void WriteRatings(EvidenceFiles files)
    {
        File.WriteAllText(files.RatingsCsv, "PLAYER,RATING,ERROR,PLAYED\nVeloce,1934.5,12.5,200\n");
        File.WriteAllText(files.RatingsText, "Veloce Ordo report");
    }
}

internal sealed record TestRemoteSpec(string Machine = "test-machine", int? BenchMilliseconds = null, int Lease = 3600, decimal Cost = 3.29m)
    : RemoteSpec
{
    public override string MachineName => Machine;
    public override int? CcrlBenchMilliseconds => BenchMilliseconds;
    public override int LeaseSeconds => Lease;
    public override decimal WorstCaseUsd => Cost;
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal sealed class FakeProcesses : IChildProcesses
{
    public Func<ProcessStartInfo, CancellationToken, string?, Task<CapturedChild>>? Capture { get; init; }
    public Func<ProcessStartInfo, Action<RunLine>, CancellationToken, Task<ChildExit>>? Stream { get; set; }
    public Func<ProcessStartInfo, IChildConversation>? Conversation { get; init; }

    public Task<CapturedChild> CaptureAsync(ProcessStartInfo start, CancellationToken ct, string? standardInput = null) =>
        Capture?.Invoke(start, ct, standardInput) ?? throw Unexpected(start);

    public Task<ChildExit> StreamAsync(ProcessStartInfo start, Action<RunLine> onLine, CancellationToken ct) =>
        Stream?.Invoke(start, onLine, ct) ?? throw Unexpected(start);

    public IChildConversation Converse(ProcessStartInfo start) => Conversation?.Invoke(start) ?? throw Unexpected(start);

    private static InvalidOperationException Unexpected(ProcessStartInfo start) =>
        new($"Unexpected child: {start.FileName} {string.Join(' ', start.ArgumentList)}");
}

internal sealed class FakeEngine(Func<string, IEnumerable<string>>? reply = null, IEnumerable<string>? output = null, ChildExit? exit = null)
    : IChildConversation
{
    private readonly Queue<string> pending = new(output ?? []);

    public List<string> Sent { get; } = [];
    public bool Closed { get; private set; }
    public bool Disposed { get; private set; }
    public string StandardError { get; init; } = "";

    public static FakeEngine Uci(long nodes, params long[] nps)
    {
        var benches = new Queue<long>(nps);
        return new FakeEngine(line => line == "bench" ? ["info string searching", $"Bench: {nodes} nodes {benches.Dequeue()} nps"] : []);
    }

    public Task SendAsync(string line, CancellationToken ct)
    {
        Sent.Add(line);
        foreach (var response in reply?.Invoke(line) ?? [])
            pending.Enqueue(response);
        return Task.CompletedTask;
    }

    public Task<string?> ReadLineAsync(CancellationToken ct) => Task.FromResult(pending.TryDequeue(out var line) ? line : null);

    public Task<ChildExit> CloseAsync(CancellationToken ct)
    {
        Closed = true;
        return Task.FromResult(exit ?? RunnerFixture.Success);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private readonly List<(DateTimeOffset Due, TimerCallback Callback, object? State)> timers = [];
    private DateTimeOffset now = start;

    public override DateTimeOffset GetUtcNow() => now;

    public void Advance(TimeSpan delta)
    {
        now += delta;
        for (var i = timers.Count - 1; i >= 0; i--)
        {
            if (timers[i].Due <= now)
            {
                var (_, callback, state) = timers[i];
                timers.RemoveAt(i);
                callback(state);
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var entry = (now + dueTime, callback, state);
        if (dueTime != Timeout.InfiniteTimeSpan)
            timers.Add(entry);
        return new Handle(timers, entry);
    }

    private sealed class Handle(List<(DateTimeOffset Due, TimerCallback Callback, object? State)> timers,
        (DateTimeOffset Due, TimerCallback Callback, object? State) entry) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;
        public void Dispose() => timers.Remove(entry);
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
