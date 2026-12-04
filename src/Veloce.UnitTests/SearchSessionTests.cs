using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Uci;

namespace Veloce.UnitTests;

public class SearchSessionTests
{
    [Test]
    [Arguments("4k1r1/8/8/8/1P6/8/r7/7K w - - 0 1", "bestmove b4b5")]
    [Arguments("4k1r1/8/8/8/8/8/r7/7K w - - 0 1", "bestmove 0000")]
    public async Task ThrowingSearch_ReportsErrorAndStillSendsBestMove(string fen, string expectedBestMove)
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse(fen));
        var writer = new StringWriter();
        var session = new SearchSession(new UciWriter(writer), engine, (_, _, _) => throw new InvalidOperationException("search exploded"));

        await session.StartAsync(SearchSettings.DepthLimited(1));
        await session.StopAsync();

        var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await Assert.That(lines).Contains("info string search exploded");
        await Assert.That(lines[^1]).IsEqualTo(expectedBestMove);
    }
}
