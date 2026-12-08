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

    private static RunRequest.HeadToHead Request() => new(SourcePolicy.Clean, PlayOptions.Create("5+0.05", 100),
        new Target.Aws(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.Default), OpeningBooks.Sprt,
        new SprtRequest(SprtBounds.Create(SprtMode.Gain), Reuse: true));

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

    private sealed class TestHost : IExecutionHost, IAwsHostProvider
    {
        public ExecutionProfile Profile { get; } = new("linux-x64", 64, "aws:us-east-2:c7a.16xlarge", "ami-0123456789abcdef0");
        public List<string> EngineDirectories { get; } = [];
        public int Executions { get; private set; }
        public Action? AfterExecution { get; set; }

        public IExecutionHost Resolve(Target.Aws target, Repository repo) => this;

        public async Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, EvidenceFiles files, Action<RunLine> onLine, CancellationToken ct)
        {
            Executions++;
            EngineDirectories.Add(job.EngineDirectory);
            if (!File.Exists(Path.Combine(job.EngineDirectory, "candidate", "Veloce.Uci")) ||
                !File.Exists(Path.Combine(job.EngineDirectory, "baseline", "Veloce.Uci")))
                throw new InvalidOperationException("Both engines must be published before execution.");

            RunnerFixture.WriteMatch(files, "sprt_h1", concurrency: job.Match.Schedule.Concurrency);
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
