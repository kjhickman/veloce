using Veloce.Runner.Domain;
using Veloce.Runner.Processes;

namespace Veloce.Runner.Execution;

internal static class MatchValidation
{
    public static async Task<FinishReason> RequireFinishedAsync(RunId id, MatchPlan plan, ExecutionEvidence evidence, CancellationToken ct)
    {
        var (files, receipt) = evidence;
        ReceiptFile.Validate(receipt, id);
        await ReceiptFile.VerifyArtifactsAsync(evidence, ct);
        if (receipt.Stop != WorkerStop.Finished)
            throw new RunnerException(receipt.Diagnostic ?? $"Worker stopped with status {receipt.Stop}.");

        var expected = new List<(WorkerStage Stage, string? EngineName)>();
        if (plan is MatchPlan.Gauntlet gauntlet)
        {
            expected.Add((WorkerStage.Compliance, OpponentRoster.CandidateName));
            expected.AddRange(gauntlet.Roster.Engines.Select(engine => (WorkerStage.Compliance, (string?)engine.PgnName)));
        }
        else
        {
            expected.AddRange([(WorkerStage.Compliance, "candidate"), (WorkerStage.Compliance, "baseline")]);
        }

        expected.Add((WorkerStage.Fastchess, null));
        if (plan is MatchPlan.Gauntlet)
            expected.Add((WorkerStage.Ordo, null));

        if (!receipt.Stages.Select(stage => (stage.Stage, stage.EngineName)).SequenceEqual(expected)
            || receipt.Stages.Any(stage => !Succeeded(stage.Exit)))
            throw new RunnerException("Worker receipt does not show successful exits for the expected tournament stages.");

        string[] required = plan is MatchPlan.Gauntlet
            ? [files.Pgn, files.Events, files.FastchessLog, files.Anchors, files.RatingsCsv, files.RatingsText]
            : [files.Pgn, files.Events, files.FastchessLog];
        foreach (var path in required)
            if (!receipt.Artifacts.Any(digest => digest.Name == Path.GetFileName(path)))
                throw new RunnerException($"Worker receipt is missing artifact '{Path.GetFileName(path)}'.");

        var events = await ReadEventsAsync(files, plan, ct);
        if (events.StartedConcurrency != plan.Schedule.Concurrency)
            throw new RunnerException($"Fastchess started with concurrency {events.StartedConcurrency}, but the plan requested {plan.Schedule.Concurrency}.");

        return events.Finish;
    }

    public static async Task<FinishReason> ReadFinishAsync(EvidenceFiles files, MatchPlan plan, CancellationToken ct) =>
        (await ReadEventsAsync(files, plan, ct)).Finish;

    private static async Task<EventSummary> ReadEventsAsync(EvidenceFiles files, MatchPlan plan, CancellationToken ct)
    {
        var gauntlet = plan is MatchPlan.Gauntlet;
        var pgn = await MatchEvidence.ValidatePgnFileAsync(files.Pgn, ct, rejectTimeForfeits: !gauntlet);
        if (pgn.GameCount == 0)
            throw new RunnerException("Tournament PGN contains no games.");
        if (!pgn.BadGames.IsEmpty)
        {
            var first = pgn.BadGames[0];
            throw new RunnerException($"Tournament PGN has {pgn.BadGames.Length} invalid game termination(s). Game {first.Game}: {first.Termination}.");
        }

        var log = await MatchEvidence.ValidateLogFileAsync(files.FastchessLog, ct, gauntlet ? OpponentRoster.CandidateName : null);
        if (!log.IsValid)
            throw new RunnerException($"Fastchess reported {log.WarningCount} illegal PV warning(s). {log.FirstWarning}");

        return await MatchEvidence.ParseEventsFileAsync(files.Events, ct);
    }

    internal static bool Succeeded(ChildExit exit) => exit is { Code: 0, Signal: null, Canceled: false };
}
