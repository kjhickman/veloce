using Veloce.Engine;
using Veloce.Uci;

namespace Veloce.UnitTests;

public class UciCommandTests
{
    [Test]
    [Arguments("position startpos moves e2e4 e2e4 e7e5", "info string illegal move: e2e4")]
    [Arguments("position startpos moves e2e4 E2E4 e7e5", "info string illegal move: E2E4")]
    public async Task Position_IllegalMove_ReportsTokenAndStopsReplaying(string command, string expected)
    {
        var engine = new VeloceEngine();

        var lines = await TestCommands.Handle(command, engine);

        await Assert.That(lines).IsEquivalentTo(new[] { expected });
        await Assert.That(engine.Display().Fen).IsEqualTo("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1");
    }

    [Test]
    [Arguments("position startpos moves E2E4", "rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1")]
    [Arguments("position fen 4k3/P7/8/8/8/8/8/4K3 w - - 0 1 moves a7a8Q", "Q3k3/8/8/8/8/8/8/4K3 b - - 0 1")]
    public async Task Position_UppercaseMoves_AreApplied(string command, string expectedFen)
    {
        var engine = new VeloceEngine();

        var lines = await TestCommands.Handle(command, engine);

        await Assert.That(lines).IsEmpty();
        await Assert.That(engine.Display().Fen).IsEqualTo(expectedFen);
    }

    [Test]
    public async Task Position_UnknownWordAfterStartpos_StillPlaysTheMoves()
    {
        var engine = new VeloceEngine();

        await TestCommands.Handle("position startpos please moves e2e4", engine);

        await Assert.That(engine.Display().Fen).IsEqualTo("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1");
    }

    [Test]
    [Arguments("false", "position fen r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1 moves e1g1 e8c8", "2kr3r/8/8/8/8/8/8/R4RK1 w - - 2 2")]
    [Arguments("true", "position fen r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1 moves e1h1 e8a8", "2kr3r/8/8/8/8/8/8/R4RK1 w - - 2 2")]
    [Arguments("true", "position fen rk5r/pppppppp/8/8/8/8/PPPPPPPP/RK5R w HAha - 0 1 moves b1a1 b8a8", "2kr3r/pppppppp/8/8/8/8/PPPPPPPP/2KR3R w - - 2 2")]
    [Arguments("true", "position fen rk5r/pppppppp/8/8/8/8/PPPPPPPP/RK5R w KQkq - 0 1 moves b1a1 b8a8", "2kr3r/pppppppp/8/8/8/8/PPPPPPPP/2KR3R w - - 2 2")]
    public async Task Position_Castles_AreAppliedInTheNotationUciChess960Selects(string chess960, string command, string expectedFen)
    {
        var engine = new VeloceEngine();
        new UciOptions(engine).Set("UCI_Chess960", chess960);

        var lines = await TestCommands.Handle(command, engine);

        await Assert.That(lines).IsEmpty();
        await Assert.That(engine.Display().Fen).IsEqualTo(expectedFen);
    }

    [Test]
    [Arguments("stop", "bestmove 0000")]
    [Arguments("quit", "bestmove 0000")]
    [Arguments("ucinewgame", "bestmove 0000")]
    [Arguments("position startpos", "bestmove 0000")]
    [Arguments("setoption name Hsh value 1", "bestmove 0000|info string unknown option: Hsh")]
    [Arguments("go perft 0", "bestmove 0000|Nodes searched: 1")]
    [Arguments("ponderhit", "")]
    [Arguments("isready", "readyok")]
    [Arguments("joho isready", "readyok")]
    [Arguments("joho d", "")]
    [Arguments("joho", "")]
    public async Task Line_DuringASearch_StopsItFirstOnlyWhenTheCommandNeedsIt(string line, string expected)
    {
        var lines = await HandleDuringASearch(line);

        await Assert.That(string.Join('|', lines)).IsEqualTo(expected);
    }

    [Test]
    public async Task Bench_DuringASearch_StopsItFirst()
    {
        var lines = await HandleDuringASearch("bench 1");

        await Assert.That(lines[0]).IsEqualTo("bestmove 0000");
        await Assert.That(lines[^1]).StartsWith("Bench: ");
    }

    [Test]
    [Arguments("D")]
    [Arguments("\td  now")]
    public async Task OwnCommand_InOddCaseOrSpacing_IsRead(string line)
    {
        var lines = await TestCommands.Handle(line, new VeloceEngine());

        await Assert.That(lines[^1]).IsEqualTo("Fen: rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1");
    }

    private static async Task<string[]> HandleDuringASearch(string line)
    {
        var engine = new VeloceEngine();
        var options = new UciOptions(engine);
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        var session = new SearchSession(output, engine, (_, _, stop, _) =>
        {
            stop.WaitHandle.WaitOne();
            return new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);
        });
        await Program.HandleAsync("go infinite", engine, session, output, options);

        await Program.HandleAsync(line, engine, session, output, options);
        var lines = transcript.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        await session.StopAsync();

        return [.. lines.Where(written => !written.StartsWith("info depth ", StringComparison.Ordinal))];
    }
}
