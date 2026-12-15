using System.Globalization;
using Veloce.Runner.Domain;

namespace Veloce.Runner.UnitTests.Domain;

public class ReuseKeyTests
{
    private static readonly string Candidate = new('a', 40);
    private static readonly string Baseline = new('b', 40);
    private static readonly OpeningBook Book = RunnerFixture.Book(new string('c', 64));
    private const string Runtime = "osx-arm64:sha256:abc123";

    [Test]
    public async Task ReuseKeyFormatsExactVersionedMetadataAndRoundTripsUnderNonEnglishCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var key = Key();
            var line = key.Format();

            await Assert.That(line).IsEqualTo($"Reuse key: v=4 candidate={Candidate} baseline={Baseline} mode=nonreg tc=5+0.05 rounds=1000 threads=1 concurrency=5 hash=16 elo0=-4.5 elo1=0 book=8moves_v3.pgn:16:{Book.Sha256} target=local runtime={Runtime}");
            await Assert.That(ReuseKey.TryParse(line, out var parsed)).IsTrue();
            await Assert.That(parsed).IsEqualTo(key);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Test]
    public async Task MaterialMatchInputsSeparateReuseKeys()
    {
        var original = Key();

        await Assert.That(Parsed(Key(threads: 10))).IsNotEqualTo(original);
        await Assert.That(Parsed(Key(hash: 256))).IsNotEqualTo(original);
        await Assert.That(Parsed(Key(target: "aws:us-east-2:c7a.16xlarge"))).IsNotEqualTo(original);
        await Assert.That(Parsed(Key(runtime: "osx-arm64:sha256:abc124"))).IsNotEqualTo(original);
        await Assert.That(Parsed(Key(book: RunnerFixture.Book(new string('d', 64))))).IsNotEqualTo(original);
        await Assert.That(Parsed(Key(book: new OpeningBook.Pgn(Book.File, Book.Sha256, 8)))).IsNotEqualTo(original);
        await Assert.That(Parsed(Key(book: new OpeningBook.Epd("8moves_v3.epd", Book.Sha256)))).IsNotEqualTo(original);
        await Assert.That(Parsed(Key(elo0: -4))).IsNotEqualTo(original);
        await Assert.That(Parsed(Key(mode: SprtMode.Gain))).IsNotEqualTo(original);
        await Assert.That(Parsed(Key(ponder: true))).IsNotEqualTo(original);
    }

    [Test]
    public async Task APonderKeyNamesPonderAndRoundTrips()
    {
        var key = Key(ponder: true);

        await Assert.That(key.Format()).Contains(" hash=16 ponder=on elo0=-4.5 ");
        await Assert.That(Parsed(key)).IsEqualTo(key);
    }

    [Test]
    [Arguments("threads=1", "threads=1 threads=10")]
    [Arguments("hash=16", "hash=0")]
    [Arguments("hash=16", "hash=16384000")]
    [Arguments("hash=16", "hash=-16")]
    [Arguments("v=4", "v=3")]
    [Arguments("threads=1", "version=1")]
    [Arguments(" threads=1", "")]
    [Arguments("threads=1", "threads=0")]
    [Arguments("threads=1", "threads=1 ")]
    [Arguments("threads=1", "threads=1\t")]
    [Arguments("threads=1", "threads=1\n")]
    [Arguments("tc=5+0.05", "tc=5+0,05")]
    [Arguments("mode=nonreg", "mode=Nonreg")]
    [Arguments("elo0=-4.5", "elo0=-4,5")]
    [Arguments("elo0=-4.5", "elo0=1")]
    [Arguments("target=local", "target=")]
    [Arguments("target=local", "target= local")]
    [Arguments("target=local", "target=lo\u00a0cal")]
    [Arguments("Reuse key: ", "Not a reuse key: ")]
    [Arguments("book=8moves_v3.pgn:16:", "book=8moves_v3.pgn:")]
    [Arguments("book=8moves_v3.pgn:16:", "book=8moves_v3.pgn:0:")]
    [Arguments("book=8moves_v3.pgn:16:", "book=8moves_v3.epd:16:")]
    [Arguments("book=8moves_v3.pgn:16:", "book=../8moves_v3.pgn:16:")]
    [Arguments("hash=16", "hash=16 ponder=off")]
    [Arguments("hash=16", "hash=16 ponder=true")]
    public async Task ReuseKeyRejectsInexactOrInvalidFields(string original, string replacement)
    {
        var invalid = Key().Format().Replace(original, replacement, StringComparison.Ordinal);

        await Assert.That(ReuseKey.TryParse(invalid, out _)).IsFalse();
    }

    private static ReuseKey? Parsed(ReuseKey key)
    {
        if (!ReuseKey.TryParse(key.Format(), out var parsed))
            throw new InvalidOperationException("Could not parse a formatted reuse key.");
        return parsed;
    }

    private static ReuseKey Key(int threads = 1, string target = "local", string runtime = Runtime,
        OpeningBook? book = null, decimal elo0 = -4.5m, SprtMode mode = SprtMode.Nonreg, int hash = 16, bool ponder = false) =>
        new(Candidate, Baseline, SprtBounds.Create(mode, elo0, 0), new MatchSchedule(TimeControl.Parse("5+0.05"),
            1000, threads, 5, hash), book ?? Book, target, runtime, ponder);
}
