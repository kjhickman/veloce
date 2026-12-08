using System.Collections.Immutable;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;

namespace Veloce.Runner.Workspace;

internal sealed record ReusableResult(RunOutcome.Decided Outcome, ReuseKey Key, ImmutableArray<string> SummaryLines, string DecisionLine);

internal sealed class ResultStore
{
    private static readonly string[] SummaryPrefixes = ["Elo:", "Games:", "Ptnml(0-2):", "LLR:"];

    public async Task<ReusableResult?> FindReusableAsync(Repository repo, ReuseKey expectedKey, CancellationToken ct)
    {
        var plan = expectedKey.Plan;
        var root = MatchDirectory(repo, plan);
        if (!Directory.Exists(root))
            return null;

        foreach (var directory in Directory.EnumerateDirectories(root).OrderDescending(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var files = new EvidenceFiles(directory);
            if (!File.Exists(files.RunLog))
                continue;

            try
            {
                var id = RunId.Parse(Path.GetFileName(directory));
                ReuseKey? key = null;
                string? lastLine = null;
                await foreach (var line in File.ReadLinesAsync(files.RunLog, ct))
                {
                    lastLine = line;
                    if (line.StartsWith(ReuseKey.Prefix, StringComparison.Ordinal)
                        && (key is not null || !ReuseKey.TryParse(line, out key)))
                        throw new RunnerException("Invalid or duplicated SPRT reuse key.");
                }

                if (key != expectedKey || lastLine is not ("SPRT result: H0 accepted" or "SPRT result: H1 accepted"))
                    continue;

                var receipt = await ReceiptFile.ReadAsync(files, id, ct);
                var reason = await MatchValidation.RequireFinishedAsync(id, plan, new ExecutionEvidence(files, receipt), ct);
                if (ResultRun.DecisionFor(reason) is not { } decision || lastLine != ResultRun.DecisionLine(decision))
                    continue;

                var summaries = new Queue<string>(4);
                await foreach (var line in File.ReadLinesAsync(files.FastchessLog, ct))
                {
                    if (!SummaryPrefixes.Any(prefix => line.StartsWith(prefix, StringComparison.Ordinal)))
                        continue;
                    if (summaries.Count == 4)
                        summaries.Dequeue();
                    summaries.Enqueue(line);
                }

                return new ReusableResult(new RunOutcome.Decided(directory, decision, Reused: true), key, [.. summaries], lastLine);
            }
            catch (Exception ex) when (ex is RunnerException or UsageException or IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }

        return null;
    }

    public ResultRun Begin(Repository repo, RunId id, MatchPlan plan, ReuseKey? key, SourceSnapshots snapshots, bool isDirty)
    {
        var directory = Directory.CreateDirectory(Path.Combine(MatchDirectory(repo, plan), id.Value)).FullName;
        var files = new EvidenceFiles(directory);
        var partial = files.RunLog + ".partial";
        if (File.Exists(files.RunLog))
            throw new RunnerException($"Run '{id}' already has a finalized log.");

        var log = new StreamWriter(new FileStream(partial, FileMode.CreateNew, FileAccess.Write)) { AutoFlush = true };
        try
        {
            switch (plan)
            {
                case MatchPlan.HeadToHead { Sprt: { } bounds }:
                    log.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"SPRT {bounds.Mode.ToString().ToLowerInvariant()} (elo0={bounds.Elo0}, elo1={bounds.Elo1})"));
                    if (key is not null)
                        log.WriteLine(key.Format());
                    break;
                case MatchPlan.HeadToHead:
                    log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Fixed match: {plan.Schedule.Rounds} opening pairs, no SPRT stop"));
                    break;
                default:
                    log.WriteLine("CCRL Elo gauntlet");
                    break;
            }

            log.WriteLine($"Opening book: {plan.Book.Describe()}");
            log.WriteLine($"Candidate commit: {snapshots.Candidate.ProvenanceCommit}");
            if (snapshots.Baseline is not null)
            {
                log.WriteLine($"Candidate tree: {snapshots.Candidate.TreeHash}");
                log.WriteLine($"Baseline commit: {snapshots.Baseline.ProvenanceCommit}");
                log.WriteLine($"Baseline tree: {snapshots.Baseline.TreeHash}");
            }
            if (isDirty)
                log.WriteLine("Dirty candidate: using the captured worktree files.");

            return new ResultRun(id, plan, files, log);
        }
        catch
        {
            log.Dispose();
            throw;
        }
    }

    private static string MatchDirectory(Repository repo, MatchPlan plan) =>
        Path.Combine(repo.MainRoot, "artifacts", "results", ResultRun.Kind(plan).Directory);
}

internal sealed class ResultRun(RunId id, MatchPlan plan, EvidenceFiles files, StreamWriter log) : IAsyncDisposable
{
    public EvidenceFiles Files { get; } = files;

    public void Append(RunLine line) => WritePrefixed(line.IsError ? "[err] " : "[out] ", line.Text);

    public void AppendDiagnostic(string text) => WritePrefixed("[runner] ", text);

    public async Task<RunOutcome> FinalizeAsync(ExecutionEvidence evidence, CancellationToken ct)
    {
        var directory = Files.Root;
        RunOutcome outcome;
        try
        {
            if (evidence.Files != Files)
                throw new RunnerException("Worker returned evidence for a different run directory.");

            var reason = await MatchValidation.RequireFinishedAsync(id, plan, evidence, ct);
            outcome = plan switch
            {
                MatchPlan.HeadToHead { Sprt: not null } => DecisionFor(reason) is { } accepted
                    ? new RunOutcome.Decided(directory, accepted, Reused: false)
                    : reason == FinishReason.Completed ? new RunOutcome.Inconclusive(directory)
                    : throw new RunnerException($"Fastchess stopped with reason {reason}."),
                MatchPlan.HeadToHead match when reason == FinishReason.Completed => new RunOutcome.Measured(directory, await MeasureAsync(match, ct)),
                MatchPlan.HeadToHead => throw new RunnerException($"The fixed match did not complete (fastchess reason {reason})."),
                _ when reason == FinishReason.Completed => new RunOutcome.Rated(directory, await Ordo.ReadVeloceRatingAsync(Files, ct)),
                _ => throw new RunnerException($"The gauntlet did not complete (fastchess reason {reason}).")
            };
        }
        catch (Exception ex) when (ex is RunnerException or IOException or UnauthorizedAccessException)
        {
            return await FailAsync(ex.Message, ct);
        }

        ct.ThrowIfCancellationRequested();
        var resultLine = outcome switch
        {
            RunOutcome.Decided decided => DecisionLine(decided.Decision),
            RunOutcome.Measured measured => measured.Stats.ResultLine(),
            _ => null
        };
        if (resultLine is not null)
            log.WriteLine(resultLine);

        await CloseAndPublishAsync(ct);
        return outcome;
    }

    public async Task<RunOutcome.Failed> FailAsync(string diagnostic, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        AppendDiagnostic($"{Kind(plan).Label} failed: {diagnostic}");
        await CloseAndPublishAsync(ct);
        return new RunOutcome.Failed(Files.Root, diagnostic);
    }

    public ValueTask DisposeAsync() => log.DisposeAsync();

    internal static (string Directory, string Label) Kind(MatchPlan plan) => plan switch
    {
        MatchPlan.HeadToHead { Sprt: not null } => ("sprt", "SPRT"),
        MatchPlan.HeadToHead => ("match", "Match"),
        _ => ("gauntlet", "Gauntlet")
    };

    internal static SprtDecision? DecisionFor(FinishReason reason) => reason switch
    {
        FinishReason.SprtH0 => SprtDecision.H0,
        FinishReason.SprtH1 => SprtDecision.H1,
        _ => null
    };

    internal static string DecisionLine(SprtDecision decision) => $"SPRT result: {decision} accepted";

    private async Task<MatchStats> MeasureAsync(MatchPlan.HeadToHead match, CancellationToken ct)
    {
        var stats = await MatchEvidence.ParseStatsFileAsync(Files.FastchessLog, match, ct);
        var pgn = await MatchEvidence.ValidatePgnFileAsync(Files.Pgn, ct);
        if (pgn.GameCount != stats.Games)
            throw new RunnerException($"Tournament PGN has {pgn.GameCount} games, but fastchess reports {stats.Games}.");

        return stats;
    }

    private void WritePrefixed(string prefix, string text)
    {
        using var lines = new StringReader(text);
        var line = lines.ReadLine();
        do
        {
            log.WriteLine(prefix + line);
        } while ((line = lines.ReadLine()) is not null);
    }

    private async Task CloseAndPublishAsync(CancellationToken ct)
    {
        await log.DisposeAsync();
        ct.ThrowIfCancellationRequested();
        File.Move(Files.RunLog + ".partial", Files.RunLog);
    }
}
