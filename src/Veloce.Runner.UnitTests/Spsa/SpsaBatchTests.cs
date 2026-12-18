using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Spsa;

namespace Veloce.Runner.UnitTests.Spsa;

public class SpsaBatchTests
{
    private static readonly SpsaPerturbation Perturbation = new(Batch: 12, K: 97, Signs: [1, -1], Plus: [95, 3], Minus: [65, 4]);

    [Test]
    public async Task ABatchPlaysPlusAgainstMinusWithTheirValuesUnderTheSprtRules()
    {
        var plan = SpsaFixture.Plan();
        var openingSeed = new SpsaDraw(plan.Seed, 12).OpeningSeed.ToString(CultureInfo.InvariantCulture);

        var arguments = SpsaBatch.Arguments(plan, "/work/engine/Veloce.Uci", "/books/UHO_Lichess_4852_v1.epd", Perturbation, pairs: 8, concurrency: 1);

        await Assert.That(arguments.SequenceEqual([
            "-engine", "name=plus", "cmd=/work/engine/Veloce.Uci", "proto=uci", "option.Hash=16", "option.Threads=1",
            "option.Tune_ReverseFutilityMargin=95", "option.Tune_QuietMovePruningMaxDepth=3",
            "-engine", "name=minus", "cmd=/work/engine/Veloce.Uci", "proto=uci", "option.Hash=16", "option.Threads=1",
            "option.Tune_ReverseFutilityMargin=65", "option.Tune_QuietMovePruningMaxDepth=4",
            "-each", "tc=5+0.05", "-rounds", "8", "-repeat", "-concurrency", "1",
            "-openings", "file=/books/UHO_Lichess_4852_v1.epd", "format=epd", "order=random", "-srand", openingSeed,
            "-resign", "movecount=3", "score=1000", "twosided=true", "-maxmoves", "200",
            "-pgnout", "file=games.pgn", "notation=san", "append=false", "min=false", "-autosaveinterval", "0", "-tournament", "roundrobin"
        ])).IsTrue();
    }

    [Test]
    public async Task EachBatchDrawsItsOwnOpeningsAndAPgnBookKeepsItsPlyLimit()
    {
        var plan = SpsaFixture.Plan() with { Book = OpeningBooks.EightMoves.Book.Token };

        var first = SpsaBatch.Arguments(plan, "engine", "book.pgn", Perturbation, pairs: 3, concurrency: 6);
        var next = SpsaBatch.Arguments(plan, "engine", "book.pgn", Perturbation with { Batch = 13 }, pairs: 3, concurrency: 6);

        var openings = first.IndexOf("-openings");
        await Assert.That(first.Skip(openings).Take(6).SequenceEqual(["-openings", "file=book.pgn", "format=pgn", "order=random", "plies=16", "-srand"])).IsTrue();
        await Assert.That(first[first.IndexOf("-rounds") + 1]).IsEqualTo("3");
        await Assert.That(first[first.IndexOf("-concurrency") + 1]).IsEqualTo("6");
        await Assert.That(first[first.IndexOf("-srand") + 1]).IsNotEqualTo(next[next.IndexOf("-srand") + 1]);
        await Assert.That(first.Contains("-ratinginterval")).IsFalse();
    }

    [Test]
    public async Task ACompleteBatchReadsThePlusScoreFromTheFinalSummary()
    {
        var reading = SpsaBatch.Read(SpsaFixture.Played(wins: 6, losses: 4, draws: 6), pairs: 8);

        await Assert.That(reading).IsEqualTo(new BatchReading.Played(new BatchScore(6, 4, 6)));
    }

    [Test]
    [Arguments("Warning; plus doesn't have option Tune_ReverseFutilityMargin", "rejected a tuned option")]
    [Arguments("Warning; Illegal PV move e2e5 from minus", "illegal PV")]
    public async Task ABatchWithAnEngineWarningIsLost(string warning, string reason)
    {
        var reading = SpsaBatch.Read(SpsaFixture.Played(6, 4, 6, extraOutput: warning), pairs: 8);

        await Assert.That(reading is BatchReading.Lost lost && lost.Reason.Contains(reason, StringComparison.Ordinal)
            && lost.Reason.Contains(warning, StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task AWarningOnStandardErrorLosesTheBatchToo()
    {
        var output = SpsaFixture.Played(6, 4, 6) with { StandardError = "Warning; minus doesn't have option Tune_ReverseFutilityMargin\n" };

        await Assert.That(SpsaBatch.Read(output, pairs: 8) is BatchReading.Lost).IsTrue();
    }

    [Test]
    [Arguments("time forfeit")]
    [Arguments("illegal move")]
    [Arguments("abandoned")]
    [Arguments("stalled connection")]
    [Arguments("disconnect")]
    public async Task ABatchWithAGameTheMatchPathRejectsIsLost(string termination)
    {
        var reading = SpsaBatch.Read(SpsaFixture.Played(6, 4, 6, termination), pairs: 8);

        await Assert.That(reading).IsEqualTo(new BatchReading.Lost($"game 2 ended by {termination}"));
    }

    [Test]
    public async Task ABatchThatPlayedADifferentNumberOfGamesIsLost()
    {
        var short1 = SpsaBatch.Read(SpsaFixture.Played(5, 4, 5), pairs: 8);
        var unsaved = SpsaBatch.Read(SpsaFixture.Played(6, 4, 6, savedGames: 14), pairs: 8);
        var inconsistent = SpsaBatch.Read(SpsaFixture.Played(6, 4, 5, savedGames: 16, reportedGames: 16), pairs: 8);

        await Assert.That(short1 is BatchReading.Lost).IsTrue();
        await Assert.That(unsaved is BatchReading.Lost).IsTrue();
        await Assert.That(inconsistent is BatchReading.Lost).IsTrue();
    }

    [Test]
    public async Task ABatchWithoutAPlusVersusMinusSummaryIsLost()
    {
        var played = SpsaFixture.Played(6, 4, 6);
        var renamed = played with { StandardOutput = played.StandardOutput.Replace("Results of plus vs minus", "Results of candidate vs baseline") };

        await Assert.That(SpsaBatch.Read(renamed, pairs: 8) is BatchReading.Lost { Reason: "fastchess printed no 'Results of plus vs minus' summary" }).IsTrue();
    }

    [Test]
    public async Task AFastchessThatFailedOrWasCanceledIsLostWithItsLastWords()
    {
        var failed = SpsaFixture.Played(6, 4, 6, exitCode: 255) with { StandardError = "kex_exchange_identification: Connection closed by remote host\n" };
        var canceled = SpsaFixture.Played(6, 4, 6) with { Exit = new ChildExit(null, "SIGINT", true) };

        await Assert.That(SpsaBatch.Read(failed, pairs: 8)).IsEqualTo(
            new BatchReading.Lost("fastchess ended with exit 255. kex_exchange_identification: Connection closed by remote host"));
        await Assert.That(SpsaBatch.Read(canceled, pairs: 8) is BatchReading.Lost).IsTrue();
    }
}
