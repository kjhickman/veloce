using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Uci;
using Veloce.Uci.Commands;

namespace Veloce.UnitTests;

public class GoCommandTests
{
    private const string WhiteToMove = "4k3/8/8/8/8/8/8/4K3 w - - 0 1";
    private const string BlackToMove = "4k3/8/8/8/8/8/8/4K3 b - - 0 1";

    [Test]
    [Arguments(WhiteToMove, "go", 8, null, null)]
    [Arguments(WhiteToMove, "go depth 5 nodes 300", 5, null, 300L)]
    [Arguments(WhiteToMove, "go depth 0", 1, null, null)]
    [Arguments(WhiteToMove, "go movetime 250", null, 250, null)]
    [Arguments(WhiteToMove, "go movetime 250 depth 4 nodes 900", 4, 250, 900L)]
    [Arguments(WhiteToMove, "go wtime 60000 btime 30000 winc 1000 binc 500", null, 2716, null)]
    [Arguments(BlackToMove, "go wtime 60000 btime 30000 winc 1000 binc 500", null, 1341, null)]
    [Arguments(WhiteToMove, "go wtime 10000 btime 10000 movestogo 5 depth 6", 6, 1900, null)]
    [Arguments(WhiteToMove, "go infinite nodes 400", null, null, 400L)]
    public async Task Go_PassesLimitsToSearch(string fen, string command, int? depth, int? moveTimeMilliseconds, long? nodes)
    {
        var (searched, _) = await RunGo(fen, command);

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(depth, moveTimeMilliseconds, nodes) });
    }

    [Test]
    public async Task GoPonder_SearchesWithoutTimeAndKeepsClockLimitsForPonderHit()
    {
        var (searched, pending) = await RunGo(WhiteToMove, "go ponder wtime 60000 btime 60000 nodes 700");

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, null, 700) });
        await Assert.That(pending).IsEqualTo(Limits(null, 1966, 700));
    }

    private static (int? Depth, TimeSpan? MoveTime, long? Nodes) Limits(int? depth, int? moveTimeMilliseconds, long? nodes)
    {
        return (depth, moveTimeMilliseconds is { } milliseconds ? TimeSpan.FromMilliseconds(milliseconds) : null, nodes);
    }

    private static (int? Depth, TimeSpan? MoveTime, long? Nodes)? Describe(SearchSettings? settings)
    {
        if (settings is null)
        {
            return null;
        }

        return (settings.Depth == SearchSettings.UnlimitedDepth ? null : settings.Depth, settings.MoveTime, settings.NodeLimit);
    }

    private static async Task<(List<(int? Depth, TimeSpan? MoveTime, long? Nodes)> Searched, (int? Depth, TimeSpan? MoveTime, long? Nodes)? Pending)> RunGo(string fen, string command)
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse(fen));
        var output = new UciWriter(new StringWriter());
        var searched = new List<(int? Depth, TimeSpan? MoveTime, long? Nodes)>();
        var session = new SearchSession(output, engine, (settings, _, _) =>
        {
            lock (searched)
            {
                searched.Add(Describe(settings)!.Value);
            }

            return new SearchResult(null, 0, 0, 0, TimeSpan.Zero);
        });

        await GoCommand.HandleAsync(engine, session, output, command.Split(' '));
        var pending = Describe(session.PendingPonderSettings);
        await session.StopAsync();

        return (searched, pending);
    }
}
