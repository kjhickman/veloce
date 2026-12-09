using System.Diagnostics;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.UnitTests.Providers.Aws;
using Veloce.Runner.UnitTests.Workspace;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Execution;

public class TournamentRunnerTests
{
    [Test]
    public async Task CleanMissPublishesExecutesAndFinalizesThenReuseSkipsPublishAndExecution()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var setup = CreateRunner(fixture);
        var lines = new List<RunLine>();

        var first = (RunOutcome.Decided)await setup.Runner.RunAsync(Request(), lines.Add, default);

        await Assert.That(first.Decision).IsEqualTo(SprtDecision.H1);
        await Assert.That(first.Reused).IsFalse();
        await Assert.That(setup.Publishes.Count).IsEqualTo(2);
        await Assert.That(setup.Host.Executions).IsEqualTo(1);
        await Assert.That(File.ReadLines(new EvidenceFiles(first.ResultDirectory).RunLog).Last()).IsEqualTo("SPRT result: H1 accepted");
        await Assert.That(Directory.Exists(setup.Host.EngineDirectories.Single())).IsFalse();
        await Assert.That(setup.Publishes.All(publish => !Directory.Exists(publish.WorkingDirectory))).IsTrue();

        lines.Clear();
        var reused = await setup.Runner.RunAsync(Request(), lines.Add, default);

        await Assert.That(reused).IsEqualTo(first with { Reused = true });
        await Assert.That(setup.Publishes.Count).IsEqualTo(2);
        await Assert.That(setup.Host.Executions).IsEqualTo(1);
        await Assert.That(lines.Select(line => line.Text).First()).Contains(first.ResultDirectory);
        await Assert.That(lines.Any(line => line.Text.StartsWith("Reuse key: v=4 ", StringComparison.Ordinal))).IsTrue();
        await Assert.That(lines.Any(line => line.Text == "Games: 2")).IsTrue();
        await Assert.That(lines.Last().Text).IsEqualTo("SPRT result: H1 accepted");
        await Assert.That(setup.Host.EngineDirectories.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ACallerCanceledAfterExecutionDoesNotPublishAnSprtDecision()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var setup = CreateRunner(fixture);
        using var cancel = new CancellationTokenSource();
        setup.Host.AfterExecution = cancel.Cancel;

        await Assert.That(async () => await setup.Runner.RunAsync(Request(), _ => { }, cancel.Token)).Throws<OperationCanceledException>();

        await Assert.That(setup.Host.Executions).IsEqualTo(1);
        var result = new EvidenceFiles(Directory.GetDirectories(Path.Combine(fixture.Main, "artifacts", "results", "sprt")).Single());
        await Assert.That(File.Exists(result.RunLog)).IsFalse();
        await Assert.That(File.Exists(result.RunLog + ".partial")).IsTrue();
        await Assert.That(Directory.Exists(setup.Host.EngineDirectories.Single())).IsFalse();
    }

    [Test]
    public async Task AFixedMatchPublishesBothEnginesAndRunsEveryTimeWithoutReuse()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var setup = CreateRunner(fixture);
        var match = Request() with { Sprt = null };

        var first = (RunOutcome.Measured)await setup.Runner.RunAsync(match, _ => { }, default);
        var second = (RunOutcome.Measured)await setup.Runner.RunAsync(match, _ => { }, default);

        await Assert.That(setup.Publishes.Count).IsEqualTo(4);
        await Assert.That(setup.Host.Executions).IsEqualTo(2);
        await Assert.That(second.ResultDirectory).IsNotEqualTo(first.ResultDirectory);
        await Assert.That(Path.GetDirectoryName(first.ResultDirectory)).IsEqualTo(Path.Combine(fixture.Main, "artifacts", "results", "match"));
        await Assert.That(File.ReadLines(new EvidenceFiles(first.ResultDirectory).RunLog).Last()).IsEqualTo(first.Stats.ResultLine());
    }

    [Test]
    public async Task ARemoteRunFailsBeforePublishingWhenThePinnedImageLacksTheBook()
    {
        using var sandbox = new RunnerFixture();
        using var aws = new AwsFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        RunnerFixture.Write(fixture.Candidate, "artifacts/runner/images/aws/us-east-2.json",
            $$"""{"image":"{{AwsFixture.Image}}","sourceHash":"any","books":["{{OpeningBooks.EightMoves.Book.Token}}"]}""");
        var setup = CreateRunner(fixture, aws.Provider);
        var request = Request(OpeningBooks.UhoLichess.Book,
            new Target.Remote(aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, null, null))));

        await Assert.That(async () => await setup.Runner.RunAsync(request, _ => { }, default))
            .Throws<UsageException>().WithMessageContaining("does not contain opening book UHO_Lichess_4852_v1.epd");

        await Assert.That(setup.Publishes.Count).IsEqualTo(0);
        await Assert.That(Directory.Exists(Path.Combine(fixture.Main, "artifacts", "results"))).IsFalse();
        await Assert.That(aws.Calls.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ARemoteRequestIsResolvedByTheProviderWithoutStartingALocalProcess()
    {
        using var sandbox = new RunnerFixture();
        var provider = new TestHost();
        var request = Request();

        var host = await Hosts(provider).ResolveAsync(request, new Repository(sandbox.Root, sandbox.Root), null, _ => { }, default);

        await Assert.That(ReferenceEquals(host, provider)).IsTrue();
        await Assert.That(provider.Resolved.Single()).IsEqualTo(((Target.Remote)request.Target).Spec);
    }

    [Test]
    public async Task ALocalRequestNeverConsultsTheRemoteProvider()
    {
        using var sandbox = new RunnerFixture();
        var provider = new TestHost();
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        await Assert.That(async () => await Hosts(provider).ResolveAsync(Request(target: new Target.Local()),
            new Repository(sandbox.Root, sandbox.Root), null, _ => { }, canceled.Token)).ThrowsException();

        await Assert.That(provider.Resolved.Count).IsEqualTo(0);
    }

    private static ExecutionHosts Hosts(IRemoteProvider remote)
    {
        var noLocalProcesses = new FakeProcesses();
        return new ExecutionHosts(noLocalProcesses, new TournamentWorker(noLocalProcesses), remote,
            new OpeningBookStore(new HttpClient(), TimeProvider.System, OpeningBooks.All));
    }

    private static RunRequest.HeadToHead Request(OpeningBook? book = null, Target? target = null) => new(SourcePolicy.Clean,
        PlayOptions.Create("5+0.05", 100), target ?? new Target.Remote(new TestRemoteSpec()), book ?? OpeningBooks.EightMoves.Book,
        new SprtRequest(SprtBounds.Create(SprtMode.Gain), Reuse: true));

    private static (TournamentRunner Runner, TestHost Host, List<ProcessStartInfo> Publishes) CreateRunner(LinkedGitFixture fixture,
        IRemoteProvider? remote = null)
    {
        var realGit = new ChildProcesses();
        var publishes = new List<ProcessStartInfo>();
        var commands = new FakeProcesses
        {
            Capture = (start, ct, input) =>
            {
                if (start.ArgumentList.Contains("--show-toplevel"))
                {
                    start.WorkingDirectory = fixture.Candidate;
                    start.ArgumentList[1] = fixture.Candidate;
                }

                return realGit.CaptureAsync(start, ct, input);
            },
            Stream = (start, _, _) =>
            {
                if (start.FileName != "dotnet" || start.ArgumentList[0] != "publish")
                    throw new InvalidOperationException("Only synthetic dotnet publish is permitted.");
                publishes.Add(start);
                RunnerFixture.Write(start.ArgumentList[start.ArgumentList.IndexOf("--output") + 1], "Veloce.Uci", "published apphost");
                return Task.FromResult(RunnerFixture.Success);
            }
        };

        var host = new TestHost();
        var books = new OpeningBookStore(new HttpClient(), TimeProvider.System, OpeningBooks.All);
        var runner = new TournamentRunner(new EngineSources(commands),
            new ExecutionHosts(commands, new TournamentWorker(commands), remote ?? host, books), new ResultStore());
        return (runner, host, publishes);
    }

    private sealed class TestHost : IExecutionHost, IRemoteProvider
    {
        public ExecutionProfile Profile { get; } = new("linux-x64", 64, "aws:us-east-2:c7a.16xlarge", "ami-0123456789abcdef0");
        public List<string> EngineDirectories { get; } = [];
        public int Executions { get; private set; }
        public Action? AfterExecution { get; set; }

        public List<RemoteSpec> Resolved { get; } = [];

        public IExecutionHost Resolve(RemoteSpec spec, Repository repo, OpeningBook book)
        {
            Resolved.Add(spec);
            return this;
        }

        public RemoteSpec ParseTarget(RemoteTargetOptions options) => throw new NotSupportedException();

        public Task<string> BuildImageAsync(Repository repo, SshCidr? sshCidr, Action<RunLine> onLine, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RemoteResource>> StatusAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<RemoteResource>> CleanupAsync(RemoteCleanup scope, bool dryRun, CancellationToken ct) =>
            throw new NotSupportedException();

        public async Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, EvidenceFiles files, Action<RunLine> onLine, CancellationToken ct)
        {
            Executions++;
            EngineDirectories.Add(job.EngineDirectory);
            if (!File.Exists(Path.Combine(job.EngineDirectory, "candidate", "Veloce.Uci")) ||
                !File.Exists(Path.Combine(job.EngineDirectory, "baseline", "Veloce.Uci")))
                throw new InvalidOperationException("Both engines must be published before execution.");

            if (job.Match is MatchPlan.HeadToHead { Sprt: null } match)
            {
                RunnerFixture.WriteFixedMatch(files, match.Book, match.Schedule.Rounds, concurrency: match.Schedule.Concurrency);
            }
            else
            {
                RunnerFixture.WriteMatch(files, "sprt_h1", concurrency: job.Match.Schedule.Concurrency);
                await File.WriteAllTextAsync(files.FastchessLog, "Games: 2\n", ct);
            }
            onLine(new RunLine("Games: 2", false));
            var exit = RunnerFixture.Success;
            var receipt = new WorkerReceipt(1, job.Id.Value, WorkerStop.Finished,
                [new(WorkerStage.Compliance, "candidate", exit), new(WorkerStage.Compliance, "baseline", exit), new(WorkerStage.Fastchess, null, exit)],
                await ReceiptFile.HashArtifactsAsync(files, ct), null);
            await ReceiptFile.WriteAsync(files, receipt, ct);
            AfterExecution?.Invoke();
            return new ExecutionEvidence(files, receipt);
        }
    }
}
