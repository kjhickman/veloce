using Veloce.Runner.Domain;

namespace Veloce.Runner.UnitTests.Domain;

public class MatchEvidenceTests
{
    [Test]
    [Arguments("TIME Forfeit")]
    [Arguments("Illegal MOVE")]
    [Arguments("AbAnDoNeD")]
    [Arguments("STALL")]
    [Arguments("DiScOnNeCtEd")]
    public async Task PgnRejectsBadTerminationsAndIdentifiesTheGame(string termination)
    {
        using var pgn = new StringReader($"""
            [Event "SPRT"]
            [Round "1"]
            [Termination "normal"]

            [Event "SPRT"]
            [Round "2.1"]
            [White "baseline"]
            [Black "candidate"]
            [Termination "{termination}"]
            """);

        var result = MatchEvidence.ValidatePgn(pgn);

        await Assert.That(result.IsValid).IsFalse();
        await Assert.That(result.GameCount).IsEqualTo(2);
        await Assert.That(result.BadGames.Single()).IsEqualTo(new BadGameTermination(2, "2.1", "baseline", "candidate", termination));
    }

    [Test]
    [Arguments("time forfeit", true, false)]
    [Arguments("time forfeit", false, true)]
    [Arguments("illegal move", false, false)]
    [Arguments("STALL", false, false)]
    public async Task PgnTreatsTimeForfeitsAsResultsOnlyWhenTheCallerAllowsThem(string termination, bool rejectTimeForfeits, bool valid)
    {
        using var pgn = new StringReader($"""
            [Event "Tournament"]
            [Round "1"]
            [Termination "{termination}"]
            """);

        await Assert.That(MatchEvidence.ValidatePgn(pgn, rejectTimeForfeits).IsValid).IsEqualTo(valid);
    }

    [Test]
    public async Task PgnCountsGamesWithoutLeakingHeadersAndIgnoresTerminationWordsInMoves()
    {
        using var pgn = new StringReader("""
            [Termination "time forfeit before any Event"]
            [Event "SPRT"]
            [Round "1"]
            [Termination "normal"]

            1. e4 {illegal move is commentary here} *

            [Event "SPRT"]
            [Round "2"]

            1. d4 *
            """);

        var result = MatchEvidence.ValidatePgn(pgn);

        await Assert.That(result.IsValid).IsTrue();
        await Assert.That(result.GameCount).IsEqualTo(2);
    }

    [Test]
    public async Task EmptyPgnDoesNotValidateACompletedMatch()
    {
        using var pgn = new StringReader("[Round \"1\"]\n1. e4 *");
        var result = MatchEvidence.ValidatePgn(pgn);

        await Assert.That(result.GameCount).IsEqualTo(0);
        await Assert.That(result.IsValid).IsFalse();
    }

    [Test]
    public async Task MissingPgnLogAndEventFilesFailValidation()
    {
        var files = new EvidenceFiles(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")));
        var ct = CancellationToken.None;

        await Assert.That(async () => { await MatchEvidence.ValidatePgnFileAsync(files.Pgn, ct); }).Throws<RunnerException>();
        await Assert.That(async () => { await MatchEvidence.ValidateLogFileAsync(files.FastchessLog, ct); }).Throws<RunnerException>();
        await Assert.That(async () => { await MatchEvidence.ParseEventsFileAsync(files.Events, ct); }).Throws<RunnerException>();
    }

    [Test]
    public async Task LogRejectsExactWarningPrefixForEitherEngine()
    {
        using var log = new StringReader("""
            warning; Illegal PV move candidate: g1f3
            Info; Warning; Illegal PV move baseline: g1f3
            Warning; Illegal PV move candidate: a8a9
            Warning; Illegal PV move baseline: a8a9
            Warning; illegal PV move candidate: g1f3
            """);

        var result = MatchEvidence.ValidateLog(log);

        await Assert.That(result.IsValid).IsFalse();
        await Assert.That(result.WarningCount).IsEqualTo(2);
        await Assert.That(result.FirstWarning).IsEqualTo("Warning; Illegal PV move candidate: a8a9");
    }

    [Test]
    public async Task CleanLogAllowsNearMatchesAndHumanVerdicts()
    {
        using var log = new StringReader("""
            warning; Illegal PV move in noncanonical text
            Info; Warning; Illegal PV move appears midway through this line
            SPRT: H1 was accepted
            """);

        await Assert.That(MatchEvidence.ValidateLog(log).IsValid).IsTrue();
    }

    [Test]
    [Arguments("sprt_h0", nameof(FinishReason.SprtH0))]
    [Arguments("sprt_h1", nameof(FinishReason.SprtH1))]
    [Arguments("completed", nameof(FinishReason.Completed))]
    [Arguments("interrupted", nameof(FinishReason.Interrupted))]
    [Arguments("error", nameof(FinishReason.Error))]
    public async Task ReadsConcurrencyAndFinishOnlyFromTournamentEvents(string reason, string expected)
    {
        using var events = new StringReader($$"""
            {"event":"tournament_started","concurrency":63}
            {"event":"game_finished","reason":"sprt_h1","concurrency":1}
            {"event":"tournament_finished","reason":"{{reason}}"}
            {"event":"info","reason":"sprt_h0"}
            """);

        await Assert.That(MatchEvidence.ParseEvents(events)).IsEqualTo(new EventSummary(63, Enum.Parse<FinishReason>(expected)));
    }

    [Test]
    public async Task AHumanH1MessageDoesNotTurnTheRoundCapIntoADecision()
    {
        using var events = new StringReader("""
            {"event":"tournament_started","concurrency":2}
            {"event":"info","message":"SPRT: H1 was accepted"}
            {"event":"tournament_finished","reason":"completed","message":"SPRT: H1 was accepted"}
            """);

        await Assert.That(MatchEvidence.ParseEvents(events).Finish).IsEqualTo(FinishReason.Completed);
    }

    [Test]
    [Arguments("")]
    [Arguments("{")]
    [Arguments("42")]
    [Arguments("{\"event\":\"Tournament_Finished\",\"reason\":\"completed\"}")]
    [Arguments("{\"Event\":\"tournament_finished\",\"reason\":\"completed\"}")]
    [Arguments("{\"event\":\"tournament_finished\"}")]
    [Arguments("{\"event\":\"tournament_finished\",\"reason\":1}")]
    [Arguments("{\"event\":\"tournament_finished\",\"reason\":\"h1\"}")]
    [Arguments("{\"event\":\"tournament_finished\",\"reason\":\"completed\"}\n{\"event\":\"tournament_finished\",\"reason\":\"completed\"}")]
    [Arguments("{\"event\":\"tournament_finished\",\"reason\":\"completed\"}\nSPRT: H1 was accepted")]
    public async Task FinishReasonRequiresExactlyOneWellFormedRecognizedTerminalEvent(string contents)
    {
        using var reader = new StringReader("{\"event\":\"tournament_started\",\"concurrency\":2}\n" + contents);

        await Assert.That(() => MatchEvidence.ParseEvents(reader)).Throws<RunnerException>();
    }

    [Test]
    public async Task StatsComeFromTheLastSummaryBlockOfAFastchessSprtLog()
    {
        using var log = new StringReader("""
            --------------------------------------------------
            Results of candidate vs baseline (5+0.05, 1t, 16MB, 8moves_v3.pgn):
            Elo: 12.44 +/- 8.82, nElo: 22.07 +/- 15.62
            LOS: 99.72 %, DrawRatio: 52.42 %, PairsRatio: 1.27
            Games: 1900, Wins: 354, Losses: 286, Draws: 1260, Points: 984.0 (51.79 %)
            Ptnml(0-2): [19, 180, 498, 220, 33], WL/DD Ratio: 0.16
            LLR: 2.68 (91.0%) (-2.94, 2.94) [0.00, 10.00]
            --------------------------------------------------
            Finished game 1917 (candidate vs baseline): 1-0 {White wins by adjudication}
            --------------------------------------------------
            Results of candidate vs baseline (5+0.05, 1t, 16MB, 8moves_v3.pgn):
            Elo: 13.30 +/- 8.71, nElo: 23.66 +/- 15.48
            LOS: 99.86 %, DrawRatio: 52.74 %, PairsRatio: 1.30
            Games: 1934, Wins: 362, Losses: 288, Draws: 1284, Points: 1004.0 (51.91 %)
            Ptnml(0-2): [19, 180, 510, 224, 34], WL/DD Ratio: 0.16
            LLR: 2.98 (101.3%) (-2.94, 2.94) [0.00, 10.00]
            --------------------------------------------------
            SPRT ([0.00, 10.00]) completed - H1 was accepted
            """);

        var stats = MatchEvidence.ParseStats(log, FixedMatch(OpeningBooks.EightMoves.Book, 967));

        await Assert.That(stats).IsEqualTo(new MatchStats(new EloInterval(13.30m, 8.71m), new EloInterval(23.66m, 15.48m),
            1934, 362, 288, 1284, new Pentanomial(19, 180, 510, 224, 34)));
    }

    [Test]
    public async Task ResultLineLeadsWithNEloAndReportsTheGameDrawRate()
    {
        var stats = MatchEvidence.ParseStats(new StringReader(UhoSummary), FixedMatch(OpeningBooks.UhoLichess.Book, 200));

        await Assert.That(stats.ResultLine()).IsEqualTo(
            "Match result: nElo 39.52 +/- 34.05, Elo 22.62 +/- 19.56, games 400 (W 104, L 78, D 218), draws 54.5%, ptnml [3, 37, 99, 53, 8]");
    }

    [Test]
    [Arguments("Games: 400", "Games: 400", 201, "but the plan played 201 opening pairs")]
    [Arguments("UHO_Lichess_4852_v1.epd):", "8moves_v3.pgn):", 200, "does not name opening book UHO_Lichess_4852_v1.epd")]
    [Arguments("Draws: 218", "Draws: 217", 200, "(W 104, L 78, D 217)")]
    [Arguments("[3, 37,", "[4, 37,", 200, "in 201 pairs")]
    [Arguments("nElo: 39.52", "nElo: nan", 200, "nElo 'nan', which is not a finite number")]
    [Arguments("Elo: 22.62 +/- 19.56", "Elo: inf +/- -inf", 200, "Elo 'inf', which is not a finite number")]
    [Arguments("Ptnml(0-2):", "Pentanomial:", 200, "no complete 'Results of candidate vs baseline' summary")]
    public async Task StatsRejectSummariesThatDisagreeWithThePlanOrAreNotFinite(string original, string replacement, int rounds, string diagnostic)
    {
        var book = OpeningBooks.UhoLichess.Book;
        using var log = new StringReader(UhoSummary.Replace(original, replacement, StringComparison.Ordinal));

        await Assert.That(() => MatchEvidence.ParseStats(log, FixedMatch(book, rounds))).Throws<RunnerException>().WithMessageContaining(diagnostic);
    }

    [Test]
    public async Task StatsRequireASummaryBlock()
    {
        using var log = new StringReader("Finished match\n");

        await Assert.That(() => MatchEvidence.ParseStats(log, FixedMatch(OpeningBooks.UhoLichess.Book, 200))).Throws<RunnerException>();
    }

    private const string UhoSummary = """
        Finished game 400 (baseline vs candidate): 1/2-1/2 {Draw by fifty moves rule}
        --------------------------------------------------
        Results of candidate vs baseline (5+0.05, 1t, 16MB, UHO_Lichess_4852_v1.epd):
        Elo: 22.62 +/- 19.56, nElo: 39.52 +/- 34.05
        LOS: 98.85 %, DrawRatio: 49.50 %, PairsRatio: 1.52
        Games: 400, Wins: 104, Losses: 78, Draws: 218, Points: 213.0 (53.25 %)
        Ptnml(0-2): [3, 37, 99, 53, 8], WL/DD Ratio: 0.55
        --------------------------------------------------
        Finished match
        """;

    private static MatchPlan.HeadToHead FixedMatch(OpeningBook book, int rounds) =>
        new(new MatchSchedule(TimeControl.Parse("5+0.05"), rounds, 1, 2, 16), book, null);

    [Test]
    [Arguments("")]
    [Arguments("{\"event\":\"tournament_started\"}\n")]
    [Arguments("{\"event\":\"tournament_started\",\"concurrency\":0}\n")]
    [Arguments("{\"event\":\"tournament_started\",\"concurrency\":\"2\"}\n")]
    [Arguments("{\"event\":\"tournament_started\",\"concurrency\":2.5}\n")]
    [Arguments("{\"event\":\"tournament_started\",\"concurrency\":2}\n{\"event\":\"tournament_started\",\"concurrency\":2}\n")]
    public async Task RequiresExactlyOnePositiveIntegerStartConcurrency(string contents)
    {
        using var reader = new StringReader(contents + "{\"event\":\"tournament_finished\",\"reason\":\"completed\"}");

        await Assert.That(() => MatchEvidence.ParseEvents(reader)).Throws<RunnerException>();
    }
}
