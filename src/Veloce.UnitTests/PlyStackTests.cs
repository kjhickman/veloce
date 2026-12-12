using ChessLite;
using Veloce.Search;
using Veloce.Search.Transposition;

namespace Veloce.UnitTests;

public class PlyStackTests
{
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task IsImproving_TreatsPliesAboveRootAsUnknown(int ply)
    {
        var plies = PlyStack.Create();
        plies.SetStaticEval(0, PlyStack.NoStaticEval);
        plies.SetStaticEval(1, PlyStack.NoStaticEval);

        await Assert.That(plies.IsImproving(ply, -20)).IsTrue();
    }

    [Test]
    public async Task IsImproving_WhenTwoPliesUpWasInCheck_ComparesFourPliesUp()
    {
        var plies = PlyStack.Create();
        plies.SetStaticEval(0, 40);
        plies.SetStaticEval(2, PlyStack.NoStaticEval);

        await Assert.That(plies.IsImproving(4, 40)).IsFalse();
        await Assert.That(plies.IsImproving(4, 41)).IsTrue();
    }

    [Test]
    public async Task PreviousMoves_AtRoot_ReturnsNoneForBothMoves()
    {
        var plies = PlyStack.Create();

        var (previous, beforePrevious) = plies.PreviousMoves(0);

        await Assert.That(previous.IsNone).IsTrue();
        await Assert.That(beforePrevious.IsNone).IsTrue();
    }

    [Test]
    public async Task StoreKiller_WhenMoveIsAlreadyPrimary_KeepsSecondary()
    {
        var game = new Game();
        var first = TestMoves.Find(game, "e2e4");
        var second = TestMoves.Find(game, "d2d4");
        var plies = PlyStack.Create();
        plies.StoreKiller(1, first);
        plies.StoreKiller(1, second);

        plies.StoreKiller(1, second);

        await Assert.That(plies[1].PrimaryKiller).IsEqualTo(new CompactMove(second));
        await Assert.That(plies[1].SecondaryKiller).IsEqualTo(new CompactMove(first));
    }
}
