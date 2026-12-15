using System.Collections.Immutable;
using TUnit.Assertions.Enums;
using Veloce.Runner.Ponder;

namespace Veloce.Runner.UnitTests.Ponder;

public class PonderProxyTests
{
    [Test]
    public async Task AClockSearchWithAPonderMoveStartsPonderingOnTheExpectedReplyWithOurClockAfterTheMove()
    {
        var wire = new Wire();

        wire.Gui("position startpos moves e2e4", 0);
        wire.Gui("go wtime 10000 btime 9000 winc 100 binc 100", 0);
        wire.Engine("info depth 12 score cp 20 pv e7e5 g1f3", 200);
        wire.Engine("bestmove e7e5 ponder g1f3", 250);

        await Assert.That(wire.ToGui).IsEquivalentTo(["info depth 12 score cp 20 pv e7e5 g1f3", "bestmove e7e5 ponder g1f3"], CollectionOrdering.Matching);
        await Assert.That(wire.ToEngine).IsEquivalentTo([
            "position startpos moves e2e4",
            "go wtime 10000 btime 9000 winc 100 binc 100",
            "position startpos moves e2e4 e7e5 g1f3",
            "go ponder wtime 10000 btime 8850 winc 100 binc 100"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("position startpos", "go wtime 5000 btime 5000 winc 50 binc 50", "bestmove e2e4 ponder e7e5", 120,
        "position startpos moves e2e4 e7e5", "go ponder wtime 4930 btime 5000 winc 50 binc 50")]
    [Arguments("position fen 4k3/8/8/8/8/8/8/4K2R b K - 0 1", "go wtime 3000 btime 4000", "bestmove e8d8 ponder h1h8", 500,
        "position fen 4k3/8/8/8/8/8/8/4K2R b K - 0 1 moves e8d8 h1h8", "go ponder wtime 3000 btime 3500")]
    [Arguments("position fen 4k3/8/8/8/8/8/8/4K2R b K - 0 1 moves e8d8", "go wtime 3000 btime 4000 winc 10 binc 20 movestogo 7",
        "bestmove h1h8 ponder d8c7", 1000,
        "position fen 4k3/8/8/8/8/8/8/4K2R b K - 0 1 moves e8d8 h1h8 d8c7", "go ponder wtime 2010 btime 4000 winc 10 binc 20 movestogo 7")]
    public async Task ThePonderClockChargesOnlyTheSideThatMovedAndCreditsItsIncrement(string position, string go, string bestmove,
        int thinkMilliseconds, string ponderPosition, string ponderGo)
    {
        var wire = new Wire();
        wire.Gui(position, 0);
        wire.Gui(go, 0);
        wire.Clear();

        wire.Engine(bestmove, thinkMilliseconds);

        await Assert.That(wire.ToEngine).IsEquivalentTo([ponderPosition, ponderGo], CollectionOrdering.Matching);
    }

    [Test]
    public async Task APonderHitSendsOnlyPonderhitAndTheNextPonderUsesTheGuiClockFromTheHit()
    {
        var wire = Pondering();

        wire.Gui("isready", 300);
        wire.Engine("info depth 9 score cp -10 pv b8c6", 400);
        wire.Engine("readyok", 401);
        wire.Gui("position startpos moves e2e4 e7e5 g1f3", 1000);
        wire.Gui("isready", 1000);
        wire.Engine("readyok", 1001);
        wire.Gui("go wtime 9850 btime 8850 winc 100 binc 100", 1000);
        wire.Engine("info depth 14 score cp 15 pv b8c6", 1100);
        wire.Engine("bestmove b8c6 ponder f1b5", 1300);

        await Assert.That(wire.ToEngine).IsEquivalentTo([
            "isready",
            "isready",
            "ponderhit",
            "position startpos moves e2e4 e7e5 g1f3 b8c6 f1b5",
            "go ponder wtime 9850 btime 8650 winc 100 binc 100"
        ], CollectionOrdering.Matching);
        await Assert.That(wire.ToGui).IsEquivalentTo(["readyok", "readyok", "info depth 14 score cp 15 pv b8c6", "bestmove b8c6 ponder f1b5"],
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task APonderMissStopsThePonderSwallowsItsOutputThenSearchesTheRealPosition()
    {
        var wire = Pondering();

        wire.Engine("info depth 10 score cp 30 pv b8c6", 500);
        wire.Gui("position startpos moves e2e4 e7e5 d2d4", 1000);
        wire.Gui("go wtime 9850 btime 8850 winc 100 binc 100", 1000);
        var engineAtStop = wire.ToEngine.ToArray();
        wire.Engine("info depth 11 score cp 30 pv b8c6", 1001);
        wire.Engine("bestmove b8c6 ponder g1f3", 1002);
        wire.Engine("info depth 3 score cp 40 pv e5d4", 1010);
        wire.Engine("bestmove e5d4 ponder d1d4", 1200);

        await Assert.That(engineAtStop).IsEquivalentTo(["stop"], CollectionOrdering.Matching);
        await Assert.That(wire.ToEngine).IsEquivalentTo([
            "stop",
            "position startpos moves e2e4 e7e5 d2d4",
            "go wtime 9850 btime 8850 winc 100 binc 100",
            "position startpos moves e2e4 e7e5 d2d4 e5d4 d1d4",
            "go ponder wtime 9850 btime 8750 winc 100 binc 100"
        ], CollectionOrdering.Matching);
        await Assert.That(wire.ToGui).IsEquivalentTo(["info depth 3 score cp 40 pv e5d4", "bestmove e5d4 ponder d1d4"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task IsreadyIsAnsweredWhilePonderingWithoutStoppingThePonder()
    {
        var wire = Pondering();

        wire.Gui("isready");
        wire.Engine("info depth 8 score cp 5 pv b8c6");
        wire.Engine("readyok");

        await Assert.That(wire.ToEngine).IsEquivalentTo(["isready"], CollectionOrdering.Matching);
        await Assert.That(wire.ToGui).IsEquivalentTo(["readyok"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("ucinewgame")]
    [Arguments("setoption name Hash value 32")]
    [Arguments("stop")]
    [Arguments("uci")]
    public async Task AnyOtherGuiCommandEndsThePonderBeforeTheEngineSeesIt(string command)
    {
        var wire = Pondering();

        wire.Gui(command);
        wire.Gui("isready");
        var engineAtStop = wire.ToEngine.ToArray();
        wire.Engine("info depth 9 score cp 5 pv b8c6");
        wire.Engine("bestmove b8c6 ponder f1b5");

        await Assert.That(engineAtStop).IsEquivalentTo(["stop"], CollectionOrdering.Matching);
        await Assert.That(wire.ToEngine).IsEquivalentTo(["stop", command, "isready"], CollectionOrdering.Matching);
        await Assert.That(wire.ToGui).IsEmpty();
    }

    [Test]
    public async Task QuitEndsThePonderThenQuitsAndNothingFollowsIt()
    {
        var wire = Pondering();

        wire.Gui("quit");
        wire.Engine("bestmove b8c6");
        wire.Gui("isready");
        wire.Gui("position startpos");

        await Assert.That(wire.ToEngine).IsEquivalentTo(["stop", "quit"], CollectionOrdering.Matching);
        await Assert.That(wire.ToGui).IsEmpty();
    }

    [Test]
    public async Task ABestmoveWithoutAPonderMoveLeavesTheEngineIdle()
    {
        var wire = new Wire();
        wire.Gui("position startpos");
        wire.Gui("go wtime 1000 btime 1000");
        wire.Clear();

        wire.Engine("bestmove e2e4");
        wire.Gui("isready");
        wire.Engine("readyok");

        await Assert.That(wire.ToEngine).IsEquivalentTo(["isready"], CollectionOrdering.Matching);
        await Assert.That(wire.ToGui).IsEquivalentTo(["bestmove e2e4", "readyok"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("go movetime 100")]
    [Arguments("go depth 6")]
    [Arguments("go nodes 5000")]
    [Arguments("go infinite")]
    [Arguments("go wtime 1000 btime 1000 movetime 100")]
    public async Task OnlyAClockSearchStartsPondering(string go)
    {
        var wire = new Wire();
        wire.Gui("position startpos");
        wire.Gui(go);
        wire.Clear();

        wire.Engine("bestmove e2e4 ponder e7e5");

        await Assert.That(wire.ToEngine).IsEmpty();
        await Assert.That(wire.ToGui).IsEquivalentTo(["bestmove e2e4 ponder e7e5"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task APonderSearchThatEndsOnItsOwnIsReplacedByAFreshSearchOnTheNextGo()
    {
        var wire = Pondering();

        wire.Engine("bestmove b8c6 ponder f1b5");
        wire.Gui("position startpos moves e2e4 e7e5 g1f3", 1000);
        wire.Gui("go wtime 9850 btime 8850 winc 100 binc 100", 1000);

        await Assert.That(wire.ToEngine).IsEquivalentTo(["position startpos moves e2e4 e7e5 g1f3", "go wtime 9850 btime 8850 winc 100 binc 100"],
            CollectionOrdering.Matching);
        await Assert.That(wire.ToGui).IsEmpty();
    }

    private static Wire Pondering()
    {
        var wire = new Wire();
        wire.Gui("position startpos moves e2e4", 0);
        wire.Gui("go wtime 10000 btime 9000 winc 100 binc 100", 0);
        wire.Engine("bestmove e7e5 ponder g1f3", 250);
        wire.Clear();
        return wire;
    }

    private sealed class Wire
    {
        private readonly PonderProxy proxy = new();

        public List<string> ToEngine { get; } = [];
        public List<string> ToGui { get; } = [];

        public void Gui(string line, int milliseconds = 0) => Record(proxy.FromGui(line, TimeSpan.FromMilliseconds(milliseconds)));

        public void Engine(string line, int milliseconds = 0) => Record(proxy.FromEngine(line, TimeSpan.FromMilliseconds(milliseconds)));

        public void Clear()
        {
            ToEngine.Clear();
            ToGui.Clear();
        }

        private void Record(ImmutableArray<UciSend> sends)
        {
            foreach (var send in sends)
                (send.To == Peer.Engine ? ToEngine : ToGui).Add(send.Line);
        }
    }
}
