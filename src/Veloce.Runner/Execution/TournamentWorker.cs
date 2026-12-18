using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Ponder;
using Veloce.Runner.Processes;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Execution;

internal sealed record WorkerEnvironment(
    string FastchessPath, string RunnerPath, string? OrdoPath, string BookPath, string? OpponentsDirectory, string EngineRid, int Cores);

internal sealed record WorkerEngine(string PgnName, string ExePath, string WorkingDirectory,
    ImmutableSortedDictionary<string, string> UciOptions);

internal enum WorkerStage { Compliance, Fastchess, Ordo }
internal enum WorkerStop { Finished, Failed, Canceled }
internal sealed record StageExit(WorkerStage Stage, string? EngineName, ChildExit Exit);
internal sealed record ArtifactDigest(string Name, long Bytes, string Sha256);
internal sealed record WorkerReceipt(int ProtocolVersion, string RunId, WorkerStop Stop,
    ImmutableArray<StageExit> Stages, ImmutableArray<ArtifactDigest> Artifacts, string? Diagnostic);
internal sealed record ExecutionEvidence(EvidenceFiles Files, WorkerReceipt Receipt);

internal sealed class TournamentWorker(IChildProcesses processes)
{
    public async Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, WorkerEnvironment host, EvidenceFiles files,
        Action<RunLine> onLine, CancellationToken ct)
    {
        var stages = ImmutableArray.CreateBuilder<StageExit>();
        var stop = WorkerStop.Finished;
        string? diagnostic = null;
        try
        {
            await RequireBookAsync(job.Match.Book, host.BookPath, ct);

            var engines = ResolveEngines(job, host);
            foreach (var engine in engines)
            {
                var compliance = Start(host.FastchessPath, engine.WorkingDirectory, "--compliance", engine.ExePath);
                CheckExit(WorkerStage.Compliance, engine.PgnName, await processes.StreamAsync(compliance, onLine, ct));
            }

            ChildExit fastchessExit;
            await using (var rawLog = File.CreateText(files.FastchessLog))
            {
                fastchessExit = await processes.StreamAsync(BuildFastchessStartInfo(job.Match, engines, host, files), line =>
                {
                    rawLog.WriteLine(line.Text);
                    onLine(line);
                }, ct);
            }
            await CompactEventsAsync(files.Events, CancellationToken.None);
            CheckExit(WorkerStage.Fastchess, null, fastchessExit);

            if (job.Match is MatchPlan.Gauntlet gauntlet)
            {
                if (await MatchValidation.ReadFinishAsync(files, gauntlet, ct) != FinishReason.Completed)
                    throw new RunnerException("A gauntlet must complete before Ordo can rate it.");
                if (host.OrdoPath is null)
                    throw new RunnerException("Ordo is required for gauntlets.");

                await File.WriteAllTextAsync(files.Anchors, Ordo.FormatAnchorsCsv(gauntlet.Roster, gauntlet.AnchorMode), ct);
                var ordo = Start(host.OrdoPath, files.Root, Ordo.BuildArguments(gauntlet.AnchorMode, files, gauntlet.Simulations, host.Cores));
                CheckExit(WorkerStage.Ordo, null, await processes.StreamAsync(ordo, onLine, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || stages.Any(stage => stage.Exit.Canceled))
        {
            stop = WorkerStop.Canceled;
            diagnostic = "The tournament was canceled.";
        }
        catch (Exception ex) when (ex is RunnerException or IOException or UnauthorizedAccessException)
        {
            stop = WorkerStop.Failed;
            diagnostic = ex.Message;
        }

        var artifacts = await ReceiptFile.HashArtifactsAsync(files, CancellationToken.None);
        if (ct.IsCancellationRequested)
        {
            stop = WorkerStop.Canceled;
            diagnostic = "The tournament was canceled.";
        }

        var receipt = new WorkerReceipt(ReceiptFile.ProtocolVersion, job.Id.Value, stop, stages.ToImmutable(), artifacts, diagnostic);
        await ReceiptFile.WriteAsync(files, receipt, CancellationToken.None);
        return new ExecutionEvidence(files, receipt);

        void CheckExit(WorkerStage stage, string? engine, ChildExit exit)
        {
            stages.Add(new StageExit(stage, engine, exit));
            ct.ThrowIfCancellationRequested();
            if (exit.Canceled)
                throw new OperationCanceledException();
            if (!MatchValidation.Succeeded(exit))
                throw new RunnerException($"{stage}{(engine is null ? "" : $" for '{engine}'")} failed (exit {exit.Code?.ToString() ?? exit.Signal ?? "unknown"}).");
        }
    }

    internal static ProcessStartInfo BuildFastchessStartInfo(MatchPlan plan, IReadOnlyList<WorkerEngine> engines,
        WorkerEnvironment host, EvidenceFiles files)
    {
        var ponder = plan is MatchPlan.HeadToHead { Ponder: true };
        var args = new List<string>();
        foreach (var engine in engines)
        {
            args.AddRange(["-engine", $"name={engine.PgnName}"]);
            if (ponder)
                args.AddRange([$"cmd={host.RunnerPath}", $"args={PonderRelay.CommandName} \"{engine.ExePath}\""]);
            else
                args.Add($"cmd={engine.ExePath}");
            args.Add("proto=uci");
            if (!string.IsNullOrEmpty(engine.WorkingDirectory))
                args.Add($"dir={engine.WorkingDirectory}");
            foreach (var (name, value) in engine.UciOptions)
                args.Add($"option.{name}={value}");
            if (ponder)
                args.Add("option.Ponder=true");
        }

        var schedule = plan.Schedule;
        args.AddRange(["-each", $"tc={schedule.TimeControl}", "-rounds", Number(schedule.Rounds), "-repeat",
            "-concurrency", Number(schedule.Concurrency), .. OpeningArguments(plan.Book, host.BookPath),
            .. AdjudicationArguments, "-pgnout", $"file={files.Pgn}",
            "notation=san", "append=false", "min=false", "-autosaveinterval", "0", "-config", $"outname={files.Config}",
            "-events", $"file={files.Events}", "info=false"]);

        if (plan is MatchPlan.HeadToHead headToHead)
        {
            args.AddRange(["-tournament", "roundrobin"]);
            if (headToHead.Sprt is { } bounds)
                args.AddRange(["-sprt", $"elo0={Number(bounds.Elo0)}", $"elo1={Number(bounds.Elo1)}",
                    $"alpha={Number(bounds.Alpha)}", $"beta={Number(bounds.Beta)}", $"model={bounds.Model}"]);
        }
        else
        {
            args.AddRange(["-tournament", "gauntlet", "-seeds", "1"]);
        }

        return Start(host.FastchessPath, files.Root, args);
    }

    internal static ImmutableArray<string> AdjudicationArguments { get; } =
        ["-resign", "movecount=3", "score=1000", "twosided=true", "-maxmoves", "200"];

    internal static string[] OpeningArguments(OpeningBook book, string path) => book switch
    {
        OpeningBook.Pgn pgn => ["-openings", $"file={path}", "format=pgn", "order=random", $"plies={Number(pgn.Plies)}"],
        _ => ["-openings", $"file={path}", "format=epd", "order=random"]
    };

    internal static async Task RequireBookAsync(OpeningBook book, string path, CancellationToken ct)
    {
        if (!File.Exists(path))
            throw new RunnerException($"Opening book {book.File} is not on this host at '{path}'.");
        if (await EngineSources.Sha256Async(path, ct) != book.Sha256)
            throw new RunnerException($"Opening book '{path}' does not match the pinned SHA-256 of {book.File}.");
    }

    internal static string OpponentExecutable(string directory, string id, string rid) =>
        Path.Combine(directory, id, EngineSources.ExecutableName(id, rid));

    private static WorkerEngine[] ResolveEngines(PreparedJob job, WorkerEnvironment host)
    {
        var threads = job.Match.Schedule.EngineThreads;
        var hash = Number(job.Match.Schedule.HashMegabytes);
        var options = ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal)
            .Add("Hash", hash).Add("Threads", Number(threads));
        if (job.Match is MatchPlan.HeadToHead)
            return [VeloceEngine("candidate", "candidate"), VeloceEngine("baseline", "baseline")];

        var gauntlet = (MatchPlan.Gauntlet)job.Match;
        var directory = host.OpponentsDirectory ?? throw new RunnerException("An opponents directory is required for gauntlets.");
        return [VeloceEngine("candidate", OpponentRoster.CandidateName), .. gauntlet.Roster.Engines.Select(opponent =>
        {
            var opponentOptions = opponent.UciOptions;
            if (opponent.SupportsHash)
                opponentOptions = opponentOptions.Add("Hash", hash);
            if (threads > 1 && !opponentOptions.ContainsKey("Threads"))
                opponentOptions = opponentOptions.Add("Threads", Number(threads));

            return RequireEngine(opponent.PgnName, OpponentExecutable(directory, opponent.Id, host.EngineRid), opponentOptions);
        })];

        WorkerEngine VeloceEngine(string kind, string pgnName) => RequireEngine(pgnName,
            Path.Combine(job.EngineDirectory, kind, EngineSources.ExecutableName("Veloce.Uci", host.EngineRid)), options);
    }

    private static WorkerEngine RequireEngine(string name, string path, ImmutableSortedDictionary<string, string> options) =>
        File.Exists(path) ? new WorkerEngine(name, path, Path.GetDirectoryName(path)!, options)
            : throw new RunnerException($"Executable for '{name}' not found at '{path}'.");

    private static ProcessStartInfo Start(string executable, string directory, params IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }

    private static async Task CompactEventsAsync(string eventsPath, CancellationToken ct)
    {
        if (!File.Exists(eventsPath))
            return;

        var compact = eventsPath + ".compact";
        try
        {
            await using (var writer = new StreamWriter(new FileStream(compact, FileMode.Create, FileAccess.Write)))
            {
                await foreach (var line in File.ReadLinesAsync(eventsPath, ct))
                {
                    if (IsVerboseEvent(line))
                        continue;
                    await writer.WriteLineAsync(line.AsMemory(), ct);
                }
            }

            File.Move(compact, eventsPath, overwrite: true);
        }
        finally
        {
            File.Delete(compact);
        }
    }

    private static bool IsVerboseEvent(string line) =>
        line.StartsWith("{\"event\":\"move\",", StringComparison.Ordinal)
        || line.StartsWith("{\"event\":\"thinking\",", StringComparison.Ordinal)
        || line.StartsWith("{\"event\":\"game_started\",", StringComparison.Ordinal);

    private static string Number<T>(T value) where T : IFormattable => value.ToString(null, CultureInfo.InvariantCulture);
}
