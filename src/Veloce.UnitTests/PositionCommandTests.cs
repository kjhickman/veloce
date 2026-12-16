using Veloce.Engine;
using Veloce.Uci;
using Veloce.Uci.Commands;

namespace Veloce.UnitTests;

public class PositionCommandTests
{
    [Test]
    public async Task Position_IllegalMove_ReportsTokenAndStopsReplaying()
    {
        var engine = new VeloceEngine();
        using var transcript = new StringWriter();

        PositionCommand.Handle(engine, new UciWriter(transcript), "position startpos moves e2e4 e2e4 e7e5".Split(' '));

        await Assert.That(transcript.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
            .IsEquivalentTo(new[] { "info string illegal move: e2e4" });
        await Assert.That(engine.WhiteToMove).IsFalse();
    }

    [Test]
    [Arguments("position startpos moves E2E4", "rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1")]
    [Arguments("position fen 4k3/P7/8/8/8/8/8/4K3 w - - 0 1 moves a7a8Q", "Q3k3/8/8/8/8/8/8/4K3 b - - 0 1")]
    public async Task Position_UppercaseMoves_AreApplied(string command, string expectedFen)
    {
        var engine = new VeloceEngine();
        using var transcript = new StringWriter();

        PositionCommand.Handle(engine, new UciWriter(transcript), command.Split(' '));

        await Assert.That(transcript.ToString()).IsEmpty();
        await Assert.That(engine.Display().Fen).IsEqualTo(expectedFen);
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
        using var transcript = new StringWriter();

        PositionCommand.Handle(engine, new UciWriter(transcript), command.Split(' '));

        await Assert.That(transcript.ToString()).IsEmpty();
        await Assert.That(engine.Display().Fen).IsEqualTo(expectedFen);
    }
}
