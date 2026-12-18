using System.Collections.Immutable;
using System.Threading.Channels;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Spsa;

namespace Veloce.Runner.UnitTests.Spsa;

internal sealed class FakeSpsaMachine(Func<FakeSpsaMachine.Launch, SpsaBatchOutput?>? play = null) : ISpsaMachine
{
    private readonly Channel<Launch> launched = Channel.CreateUnbounded<Launch>();

    public List<Launch> Launches { get; } = [];
    public IEnumerable<string> UciReply { get; init; } =
    [
        "id name Veloce 0.0.0-tune", "option name Hash type spin default 16 min 1 max 16384",
        "option name Tune_ReverseFutilityMargin type spin default 80 min 30 max 330",
        "option name Tune_QuietMovePruningMaxDepth type spin default 3 min 1 max 6", "uciok"
    ];
    public ChildExit Compliance { get; init; } = RunnerFixture.Success;
    public string EnginePath => "/engines/candidate/Veloce.Uci";
    public string BookPath => "/books/UHO_Lichess_4852_v1.epd";
    public DateTimeOffset? Deadline { get; init; }
    public TimeSpan LaunchSpacing => TimeSpan.Zero;

    public Task RequireBookAsync(OpeningBook book, CancellationToken ct) => Task.CompletedTask;

    public Task<ChildExit> CheckComplianceAsync(Action<RunLine> onLine, CancellationToken ct)
    {
        onLine(new RunLine("Compliance checks finished", false));
        return Task.FromResult(Compliance);
    }

    public IChildConversation StartEngine() => new FakeEngine(line => line == "uci" ? UciReply : []);

    public Task<SpsaBatchOutput> RunBatchAsync(long batch, ImmutableArray<string> arguments, CancellationToken ct)
    {
        var launch = new Launch(batch, arguments, new TaskCompletionSource<SpsaBatchOutput>(TaskCreationOptions.RunContinuationsAsynchronously));
        Launches.Add(launch);
        ct.Register(() => launch.Completion.TrySetResult(new SpsaBatchOutput(new ChildExit(null, "SIGINT", true), "", "", "")));
        if (play?.Invoke(launch) is { } output)
            launch.Completion.TrySetResult(output);

        launched.Writer.TryWrite(launch);
        return launch.Completion.Task;
    }

    public async Task<Launch> NextLaunchAsync(int skip = 0)
    {
        for (var skipped = 0; skipped < skip; skipped++)
            await launched.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        return await launched.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
    }

    internal sealed record Launch(long Batch, ImmutableArray<string> Arguments, TaskCompletionSource<SpsaBatchOutput> Completion)
    {
        public int Pairs => int.Parse(Arguments[Arguments.IndexOf("-rounds") + 1]);
        public int Concurrency => int.Parse(Arguments[Arguments.IndexOf("-concurrency") + 1]);

        public void Finish(SpsaBatchOutput output) => Completion.SetResult(output);

        public void Play(int wins, int losses) => Finish(SpsaFixture.Played(wins, losses, 2 * Pairs - wins - losses));
    }
}
