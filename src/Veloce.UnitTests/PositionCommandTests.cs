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
}
