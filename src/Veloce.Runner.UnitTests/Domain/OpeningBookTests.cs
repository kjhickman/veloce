using Veloce.Runner.Domain;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Domain;

public class OpeningBookTests
{
    private static readonly string Digest = new('a', 64);

    [Test]
    public async Task TokensRoundTripForBothFormats()
    {
        OpeningBook pgn = new OpeningBook.Pgn("8moves_v3.pgn", Digest, 16);
        OpeningBook epd = new OpeningBook.Epd("UHO_Lichess_4852_v1.epd", Digest);

        await Assert.That(pgn.Token).IsEqualTo($"8moves_v3.pgn:16:{Digest}");
        await Assert.That(epd.Token).IsEqualTo($"UHO_Lichess_4852_v1.epd:{Digest}");
        await Assert.That(OpeningBook.ParseToken(pgn.Token)).IsEqualTo(pgn);
        await Assert.That(OpeningBook.ParseToken(epd.Token)).IsEqualTo(epd);
    }

    [Test]
    [Arguments("../8moves_v3.pgn")]
    [Arguments("books/8moves_v3.pgn")]
    [Arguments("books\\8moves_v3.pgn")]
    [Arguments(".pgn")]
    [Arguments("8moves v3.pgn")]
    [Arguments("8moves_v3.PGN")]
    [Arguments("8moves_v3.epd")]
    public async Task PgnBooksArePlainPgnFileNames(string file) =>
        await Assert.That(() => new OpeningBook.Pgn(file, Digest, 16)).Throws<ArgumentException>();

    [Test]
    public async Task RejectsAnEpdNamedPgnAPlyLimitBelowOneAndUppercaseDigests()
    {
        await Assert.That(() => new OpeningBook.Epd("8moves_v3.pgn", Digest)).Throws<ArgumentException>();
        await Assert.That(() => new OpeningBook.Pgn("8moves_v3.pgn", Digest, 0)).Throws<ArgumentException>();
        await Assert.That(() => new OpeningBook.Pgn("8moves_v3.pgn", Digest.ToUpperInvariant(), 16)).Throws<ArgumentException>();
    }

    [Test]
    [Arguments("")]
    [Arguments("8moves_v3.pgn:#")]
    [Arguments("8moves_v3.pgn:+16:#")]
    [Arguments("8moves_v3.pgn:16:#:extra")]
    [Arguments("UHO_Lichess_4852_v1.epd:16:#")]
    public async Task ParseTokenRejectsTokensNoBookProduces(string token) =>
        await Assert.That(() => OpeningBook.ParseToken(token.Replace("#", Digest, StringComparison.Ordinal))).Throws<ArgumentException>();

    [Test]
    public async Task CatalogPinsTheCommittedBookDigests()
    {
        var openings = Path.Combine(RunnerFixture.FindRepositoryRoot(), "data", "openings");
        foreach (var pinned in OpeningBooks.All.Where(pinned => pinned.Download is null))
            await Assert.That(await EngineSources.Sha256Async(Path.Combine(openings, pinned.Book.File), default)).IsEqualTo(pinned.Book.Sha256);
    }

    [Test]
    public async Task CatalogNamesAreUniqueIgnoringCase()
    {
        var names = OpeningBooks.All.SelectMany(pinned => new[] { pinned.Id, pinned.Book.File, Path.GetFileNameWithoutExtension(pinned.Book.File) }
            .Distinct(StringComparer.OrdinalIgnoreCase)).ToArray();

        await Assert.That(names.Distinct(StringComparer.OrdinalIgnoreCase).Count()).IsEqualTo(names.Length);
    }

    [Test]
    [Arguments("8moves")]
    [Arguments("8MOVES_V3")]
    [Arguments("8moves_v3.pgn")]
    public async Task FindMatchesIdFileOrStemIgnoringCase(string name) =>
        await Assert.That(OpeningBooks.Find(name)).IsEqualTo(OpeningBooks.EightMoves.Book);

    [Test]
    public async Task FindDefaultsToTheSprtBookAndListsKnownBooksForUnknownNames()
    {
        await Assert.That(OpeningBooks.Find(null)).IsEqualTo(OpeningBooks.Find(OpeningBooks.SprtDefaultId));
        await Assert.That(() => OpeningBooks.Find("8moves_v2")).Throws<UsageException>().WithMessageContaining("Known books: 8moves (8moves_v3.pgn)");
    }

    [Test]
    public async Task GauntletsAlwaysPlayTheCcrlBook()
    {
        var gauntlet = new RunRequest.Gauntlet(SourcePolicy.Clean, PlayOptions.Create("120+1", 1), new Target.Local(), new RosterSelection());

        await Assert.That(gauntlet.Book).IsEqualTo(OpeningBooks.EightMoves.Book);
    }
}
