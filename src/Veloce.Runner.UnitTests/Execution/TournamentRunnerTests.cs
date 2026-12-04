using System.Diagnostics;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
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
        await Assert.That(Directory.Exists(Path.GetDirectoryName(setup.Host.Books[0])!)).IsFalse();
        await Assert.That(setup.Publishes.All(publish => !Directory.Exists(publish.WorkingDirectory))).IsTrue();

        lines.Clear();
        var reused = await setup.Runner.RunAsync(Request(), lines.Add, default);

        await Assert.That(reused).IsEqualTo(first with { Reused = true });
        await Assert.That(setup.Publishes.Count).IsEqualTo(2);
        await Assert.That(setup.Host.Executions).IsEqualTo(1);
        await Assert.That(lines.Select(line => line.Text).First()).Contains(first.ResultDirectory);
        await Assert.That(lines.Any(line => line.Text.StartsWith("Reuse key: v=2 ", StringComparison.Ordinal))).IsTrue();
        await Assert.That(lines.Any(line => line.Text == "Games: 2")).IsTrue();
        await Assert.That(lines.Last().Text).IsEqualTo("SPRT result: H1 accepted");
        await Assert.That(Directory.Exists(Path.GetDirectoryName(setup.Host.Books[1])!)).IsFalse();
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
        var result = new EvidenceFiles(Directory.GetDirectories(Path.Combine(fixture.Candidate, "artifacts", "results", "sprt")).Single());
        await Assert.That(File.Exists(result.RunLog)).IsFalse();
        await Assert.That(File.Exists(result.RunLog + ".partial")).IsTrue();
        await Assert.That(Directory.Exists(Path.GetDirectoryName(setup.Host.Books[0])!)).IsFalse();
    }

    private static RunRequest.Sprt Request() => new(SourcePolicy.Clean, PlayOptions.Create("5+0.05", 100),
        new Target.Fly(new FlyApp(), new FlyVm()), SprtBounds.Create(SprtMode.Gain), Reuse: true);

    private static (TournamentRunner Runner, TestHost Host, List<ProcessStartInfo> Publishes) CreateRunner(LinkedGitFixture fixture)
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
        var runner = new TournamentRunner(new EngineSources(commands), new ExecutionHosts(commands, new TournamentWorker(commands), host), new ResultStore());
        return (runner, host, publishes);
    }

    private sealed class TestHost : IExecutionHost, IFlyHostProvider
    {
        public ExecutionProfile Profile { get; } = new("linux-x64", 16, "fly:performance-16x:iad", $"@sha256:{new string('a', 64)}");
        public List<string> Books { get; } = [];
        public int Executions { get; private set; }
        public Action? AfterExecution { get; set; }

        public Task<IExecutionHost> ResolveAsync(Target.Fly target, Repository repo, OpponentRoster? opponents, OpeningSnapshot book,
            CancellationToken ct)
        {
            Books.Add(book.Path);
            return Task.FromResult<IExecutionHost>(this);
        }

        public async Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, EvidenceFiles files, Action<RunLine> onLine, CancellationToken ct)
        {
            Executions++;
            if (!File.Exists(Path.Combine(job.EngineDirectory, "candidate", "Veloce.Uci")) ||
                !File.Exists(Path.Combine(job.EngineDirectory, "baseline", "Veloce.Uci")))
                throw new InvalidOperationException("Both engines must be published before execution.");

            RunnerFixture.WriteMatch(files, "sprt_h1");
            await File.WriteAllTextAsync(files.FastchessLog, "Games: 2\n", ct);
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
