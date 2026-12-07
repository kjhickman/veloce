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
