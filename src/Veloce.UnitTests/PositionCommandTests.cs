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
}
