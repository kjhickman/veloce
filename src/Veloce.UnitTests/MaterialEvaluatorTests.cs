using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Evaluation;

namespace Veloce.UnitTests;

public class MaterialEvaluatorTests
{
    [Test]
    public async Task Evaluate_WhenSideToMoveIsWinning_ReturnsPositiveScore()
    {
        var whiteToMove = Fen.Parse("4k3/8/8/8/8/8/8/Q3K3 w - - 0 1");
        var blackToMove = Fen.Parse("q3k3/8/8/8/8/8/8/4K3 b - - 0 1");

        await Assert.That(whiteToMove.Evaluate()).IsGreaterThan(0);
        await Assert.That(blackToMove.Evaluate()).IsGreaterThan(0);
    }

    [Test]
    public async Task Evaluate_InEndgame_PrefersCentralKing()
    {
        var centralKing = Fen.Parse("7k/8/8/8/4K3/8/8/8 w - - 0 1");
        var cornerKing = Fen.Parse("7k/8/8/8/8/8/8/K7 w - - 0 1");

        await Assert.That(centralKing.Evaluate()).IsGreaterThan(cornerKing.Evaluate());
    }

    [Test]
    public async Task Evaluate_InMiddlegame_PrefersSaferKing()
    {
        var saferKing = Fen.Parse("rnbqkbnr/8/8/8/8/8/8/RNBQ1RK1 w - - 0 1");
        var exposedKing = Fen.Parse("rnbqkbnr/8/8/8/4K3/8/8/RNBQ1R2 w - - 0 1");

        await Assert.That(saferKing.Evaluate()).IsGreaterThan(exposedKing.Evaluate());
    }

    [Test]
    public async Task Evaluate_InEndgame_PrefersAdvancedPawn()
    {
        var advancedPawn = Fen.Parse("7k/8/4P3/8/8/8/8/K7 w - - 0 1");
        var startingPawn = Fen.Parse("7k/8/8/8/8/8/4P3/K7 w - - 0 1");

        await Assert.That(advancedPawn.Evaluate()).IsGreaterThan(startingPawn.Evaluate());
    }

    [Test]
    public async Task Evaluate_InEndgame_PrefersActiveRook()
    {
        var activeRook = Fen.Parse("7k/R7/8/8/8/8/8/6K1 w - - 0 1");
        var passiveRook = Fen.Parse("7k/8/8/8/8/8/8/R5K1 w - - 0 1");

        await Assert.That(activeRook.Evaluate()).IsGreaterThan(passiveRook.Evaluate());
    }

    [Test]
    public async Task Evaluate_WhenColorsAreMirrored_ReturnsSameScore()
    {
        foreach (var fen in BenchPositions.Fens)
        {
            var fields = fen.Split(' ');
            fields[0] = SwapCase(string.Join('/', fields[0].Split('/').Reverse()));
            fields[1] = fields[1] == "w" ? "b" : "w";
            fields[2] = SwapCase(fields[2]);
            if (fields[3] != "-")
            {
                fields[3] = $"{fields[3][0]}{(fields[3][1] == '3' ? '6' : '3')}";
            }

            var original = Fen.Parse(fen);
            var mirrored = Fen.Parse(string.Join(' ', fields));

            await Assert.That(original.Evaluate()).IsEqualTo(mirrored.Evaluate());
        }
    }

    private static string SwapCase(string text) =>
        new(text.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)).ToArray());
}
