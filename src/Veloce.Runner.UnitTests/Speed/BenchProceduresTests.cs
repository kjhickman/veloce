using System.Collections.Immutable;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Speed;

namespace Veloce.Runner.UnitTests.Speed;

public class BenchProceduresTests
{
    [Test]
    public async Task TimedBenchSendsThreeBenchesAndKeepsTheLast()
    {
        await using var engine = FakeEngine.Uci(500_000, 900_000, 1_100_000, 1_250_000);

        var sample = await BenchProcedures.TimedBenchAsync(engine, default);

        await Assert.That(sample).IsEqualTo(new BenchSample(500_000, 1_250_000));
        await Assert.That(engine.Sent.SequenceEqual(["bench", "bench", "bench", "quit"])).IsTrue();
        await Assert.That(engine.Closed).IsTrue();
    }

    [Test]
    public async Task ThreadedBenchSumsTheLastInfoLinePerFen()
    {
        ImmutableArray<string> fens = ["rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1", "8/8/8/8/8/8/8/4K2k w - - 0 1"];
        var search = 0;
        await using var engine = new FakeEngine(line => line switch
        {
            "uci" => ["id name Veloce", "uciok"],
            "isready" => ["readyok"],
            "go movetime 300" when ++search == 1 =>
            [
                "info depth 1 nodes 100 time 10 pv e2e4",
                "info depth 8 nodes 300000 nps 1000000 time 300 pv e2e4",
                "bestmove e2e4"
            ],
            "go movetime 300" =>
            [
                "info depth 1 nodes 50 time 5 pv e1e2",
                "info depth 10 nodes 450000 nps 1500000 time 300 pv e1e2",
                "bestmove e1e2"
            ],
            _ => []
        });

        var sample = await BenchProcedures.ThreadedAsync(engine, 4, fens, default);

        await Assert.That(sample).IsEqualTo(new BenchSample(750_000, 1_250_000));
        await Assert.That(engine.Sent.SequenceEqual([
            "uci",
            "setoption name Hash value 16",
            "setoption name Threads value 4",
            "ucinewgame", "isready", $"position fen {fens[0]}", "go movetime 300",
            "ucinewgame", "isready", $"position fen {fens[1]}", "go movetime 300",
            "quit"
        ])).IsTrue();
        await Assert.That(engine.Closed).IsTrue();
    }

    [Test]
    public async Task EarlyExitInTimedBenchClosesToDrainStderrAndFailsWithIt()
    {
        await using var engine = new FakeEngine(exit: new ChildExit(255, null, false)) { StandardError = "ssh: connection closed" };

        await Assert.That(async () => await BenchProcedures.TimedBenchAsync(engine, default))
            .Throws<RunnerException>()
            .WithMessageContaining("exit 255")
            .And.WithMessageContaining("ssh: connection closed");
        await Assert.That(engine.Closed).IsTrue();
    }

    [Test]
    public async Task EarlyExitInThreadedBenchClosesToDrainStderrAndFailsWithIt()
    {
        await using var engine = new FakeEngine(
            line => line == "uci" ? ["uciok"] : line == "isready" ? ["readyok"] : [],
            exit: new ChildExit(137, null, false))
        { StandardError = "killed by OOM" };

        await Assert.That(async () => await BenchProcedures.ThreadedAsync(engine, 2, ["8/8/8/8/8/8/8/4K2k w - - 0 1"], default))
            .Throws<RunnerException>()
            .WithMessageContaining("bestmove")
            .And.WithMessageContaining("exit 137")
            .And.WithMessageContaining("killed by OOM");
        await Assert.That(engine.Closed).IsTrue();
    }

    [Test]
    public async Task NonZeroExitAfterQuitFailsWithStderr()
    {
        var benches = new Queue<long>([100, 200, 300]);
        await using var engine = new FakeEngine(
            line => line == "bench" ? [$"Bench: 100 nodes {benches.Dequeue()} nps"] : [],
            exit: new ChildExit(1, null, false))
        { StandardError = "crash on shutdown" };

        await Assert.That(async () => await BenchProcedures.TimedBenchAsync(engine, default))
            .Throws<RunnerException>()
            .WithMessageContaining("exit 1")
            .And.WithMessageContaining("crash on shutdown");
    }

    [Test]
    [Arguments("NNUE kernel: Vector512Kernel", "Vector512Kernel")]
    [Arguments("NNUE kernel:   Vector128Kernel  ", "Vector128Kernel")]
    [Arguments("info string no kernel line", null)]
    [Arguments("NNUE kernel: ../bad", null)]
    [Arguments("NNUE kernel: ", null)]
    public async Task ReadKernelParsesValidKernelAndReturnsNullWhenAbsentOrUnsafe(string line, string? expected)
    {
        var streamed = new List<RunLine>();
        await using var probe = new FakeEngine(output: [line, "Bench: 100 nodes 1000 nps"]);

        var kernel = await BenchProcedures.ReadKernelAsync(probe, streamed.Add, default);

        await Assert.That(kernel).IsEqualTo(expected);
        await Assert.That(streamed.Select(entry => entry.Text).SequenceEqual([line, "Bench: 100 nodes 1000 nps"])).IsTrue();
        await Assert.That(probe.Closed).IsTrue();
    }

    [Test]
    public async Task ReadKernelFailsWithStderrWhenBenchExitsNonZero()
    {
        await using var probe = new FakeEngine(output: ["NNUE kernel: Vector256Kernel"], exit: new ChildExit(2, null, false))
        { StandardError = "illegal instruction" };

        await Assert.That(async () => await BenchProcedures.ReadKernelAsync(probe, null, default))
            .Throws<RunnerException>()
            .WithMessageContaining("exit 2")
            .And.WithMessageContaining("illegal instruction");
    }

    [Test]
    public async Task EventPipeEnvironmentSetsAllThreeVariables()
    {
        var environment = BenchProcedures.EventPipeEnvironment("/work/run-1/profile.nettrace");

        await Assert.That(environment.Count).IsEqualTo(3);
        await Assert.That(environment["DOTNET_EnableEventPipe"]).IsEqualTo("1");
        await Assert.That(environment["DOTNET_EventPipeOutputPath"]).IsEqualTo("/work/run-1/profile.nettrace");
        await Assert.That(environment["DOTNET_EventPipeConfig"])
            .IsEqualTo("Microsoft-DotNETCore-SampleProfiler:0xF00000000000:5,Microsoft-Windows-DotNETRuntime:0x4C14FCCBD:5");
    }

    [Test]
    public async Task ReadBenchPositionsParsesFensAndRejectsEmptyFiles()
    {
        using var sandbox = new RunnerFixture();
        RunnerFixture.Write(sandbox.Root, BenchProcedures.BenchPositionsFile, """
            internal static class BenchPositions
            {
                public static readonly string[] All =
                [
                    "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1",
                    "8/8/8/8/8/8/8/4K2k w - - 0 1",
                ];
            }
            """);

        var fens = BenchProcedures.ReadBenchPositions(sandbox.Root);

        await Assert.That(fens.SequenceEqual([
            "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1",
            "8/8/8/8/8/8/8/4K2k w - - 0 1"
        ])).IsTrue();

        RunnerFixture.Write(sandbox.Root, BenchProcedures.BenchPositionsFile, "internal static class BenchPositions { }");
        await Assert.That(() => BenchProcedures.ReadBenchPositions(sandbox.Root)).Throws<RunnerException>();
    }
}
