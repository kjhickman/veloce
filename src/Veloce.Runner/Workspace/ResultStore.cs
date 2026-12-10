using System.Collections.Immutable;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;

namespace Veloce.Runner.Workspace;

internal sealed record ReusableResult(RunOutcome.Decided Outcome, ReuseKey Key, ImmutableArray<string> SummaryLines, string DecisionLine);

internal sealed class ResultStore(TimeProvider time)
{
    private static readonly string[] SummaryPrefixes = ["Elo:", "Games:", "Ptnml(0-2):", "LLR:"];
    private static readonly string[] RunKinds = ["sprt", "match", "gauntlet"];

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

    public ResultRun Begin(Repository repo, LaunchPlan launch, MatchPlan plan, ReuseKey? key)
    {
        var id = RunId.Parse(launch.RunId);
        var directory = Directory.CreateDirectory(Path.Combine(MatchDirectory(repo, plan), id.Value)).FullName;
        var files = new EvidenceFiles(directory);
        var partial = files.RunLog + ".partial";
        if (File.Exists(files.RunLog))
            throw new RunnerException($"Run '{id}' already has a finalized log.");

        var log = new StreamWriter(new FileStream(partial, FileMode.CreateNew, FileAccess.Write)) { AutoFlush = true };
        try
        {
            launch.Write(directory);
            foreach (var line in launch.Render())
                log.WriteLine(line);
            if (key is not null)
                log.WriteLine(key.Format());

            return new ResultRun(id, plan, files, log, time);
        }
        catch
        {
            log.Dispose();
            throw;
        }
    }

    public async Task<RunStatus> ReadStatusAsync(Repository repo, RunId? id, CancellationToken ct)
    {
        var results = ResultsDirectory(repo);
        var (kind, folder) = id is null ? Newest(results) : Find(results, id);
        var runId = id ?? RunId.Parse(Path.GetFileName(folder));
        var files = new EvidenceFiles(folder);
        var plan = LaunchPlan.Read(folder, runId);
        var runnerAlive = plan?.Runner.IsAlive();
        var log = ScanLog(files);
        var stop = await ReadReceiptStopAsync(files, runId, ct);
        var rating = log.Finalized && kind == "gauntlet" ? await ReadRatingAsync(files, ct) : null;
        return RunStatus.Decide(runId, kind, folder, log.Path, log.Finalized, plan, log.Scan, runnerAlive, stop, rating, log.LastWriteAt);
    }

    private static (string Kind, string Folder) Find(string results, RunId id)
    {
        foreach (var kind in RunKinds)
        {
            var folder = Path.Combine(results, kind, id.Value);
            if (Directory.Exists(folder))
                return (kind, folder);
        }

        throw new RunnerException($"No run '{id}' under '{results}'.");
    }

    private static (string Kind, string Folder) Newest(string results)
    {
        var runs = RunKinds
            .Where(kind => Directory.Exists(Path.Combine(results, kind)))
            .SelectMany(kind => Directory.EnumerateDirectories(Path.Combine(results, kind)).Select(folder => (Kind: kind, Folder: folder)))
            .Where(run => RunId.TryParse(Path.GetFileName(run.Folder)) is not null)
            .ToList();
        return runs.Count > 0
            ? runs.MaxBy(run => Path.GetFileName(run.Folder), StringComparer.Ordinal)
            : throw new RunnerException($"No runs under '{results}'.");
    }

    private static (RunLogScan Scan, string Path, bool Finalized, DateTimeOffset? LastWriteAt) ScanLog(EvidenceFiles files)
    {
        var partial = files.RunLog + ".partial";
        foreach (var (path, finalized) in new[] { (files.RunLog, true), (partial, false), (files.RunLog, true) })
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var lastWrite = new DateTimeOffset(File.GetLastWriteTimeUtc(stream.SafeFileHandle), TimeSpan.Zero);
                using var reader = new StreamReader(stream);
                return (RunLog.Scan(ReadLines(reader)), path, finalized, lastWrite);
            }
            catch (FileNotFoundException)
            {
            }
        }

        return (RunLogScan.Empty, partial, false, null);

        static IEnumerable<string> ReadLines(StreamReader reader)
        {
            while (reader.ReadLine() is { } line)
                yield return line;
        }
    }

    private static async Task<WorkerStop?> ReadReceiptStopAsync(EvidenceFiles files, RunId id, CancellationToken ct)
    {
        try
        {
            return (await ReceiptFile.ReadAsync(files, id, ct)).Stop;
        }
        catch (RunnerException)
        {
            return null;
        }
    }

    private static async Task<string?> ReadRatingAsync(EvidenceFiles files, CancellationToken ct)
    {
        try
        {
            var rating = await Ordo.ReadVeloceRatingAsync(files, ct);
            return rating.Error is { } error
                ? string.Create(CultureInfo.InvariantCulture, $"Veloce {rating.Elo} +/- {error}")
                : string.Create(CultureInfo.InvariantCulture, $"Veloce {rating.Elo}");
        }
        catch (RunnerException)
        {
            return null;
        }
    }

    private static string ResultsDirectory(Repository repo) => Path.Combine(repo.MainRoot, "artifacts", "results");

    private static string MatchDirectory(Repository repo, MatchPlan plan) => Path.Combine(ResultsDirectory(repo), ResultRun.Kind(plan).Directory);
}

internal sealed class ResultRun(RunId id, MatchPlan plan, EvidenceFiles files, StreamWriter log, TimeProvider time) : IAsyncDisposable
{
    private bool gamesStarted;

    public EvidenceFiles Files { get; } = files;

    public void Append(RunLine line)
    {
        if (!gamesStarted && !line.IsError && line.Text.StartsWith(RunLog.StartedGame, StringComparison.Ordinal))
        {
            gamesStarted = true;
            AppendDiagnostic(RunLog.GamesStartedAt(time.GetUtcNow()));
        }

        WritePrefixed(line.IsError ? RunLog.ErrPrefix : RunLog.OutPrefix, line.Text);
    }

    public void AppendDiagnostic(string text) => WritePrefixed(RunLog.RunnerPrefix, text);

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
