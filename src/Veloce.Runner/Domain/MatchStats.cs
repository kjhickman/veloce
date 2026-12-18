using System.Globalization;

namespace Veloce.Runner.Domain;

internal sealed record EloInterval(decimal Value, decimal Error);

internal sealed record Pentanomial(int Zero, int Half, int One, int OneAndHalf, int Two)
{
    public int Pairs => Zero + Half + One + OneAndHalf + Two;
}

internal sealed record GameCounts(int Games, int Wins, int Losses, int Draws);

internal sealed record MatchStats(EloInterval Elo, EloInterval NormalizedElo, int Games, int Wins, int Losses, int Draws, Pentanomial Pairs)
{
    public string ResultLine() => string.Create(CultureInfo.InvariantCulture,
        $"Match result: nElo {NormalizedElo.Value} +/- {NormalizedElo.Error}, Elo {Elo.Value} +/- {Elo.Error}, games {Games} (W {Wins}, L {Losses}, D {Draws}), draws {Draws * 100m / Games:0.0}%, ptnml [{Pairs.Zero}, {Pairs.Half}, {Pairs.One}, {Pairs.OneAndHalf}, {Pairs.Two}]");
}
