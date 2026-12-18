using System.Collections.Immutable;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;

namespace Veloce.Runner.Workspace;

internal abstract record RunState
{
    private RunState() { }

    public sealed record Preparing(int RunnerPid) : RunState;
    public sealed record Playing(int RunnerPid) : RunState;
    public sealed record Finished(string Result) : RunState;
    public sealed record Failed(string Diagnostic) : RunState;
    public sealed record Stopped(string Reason) : RunState;
    public sealed record Unknown : RunState;
}

internal interface IRunStatus
{
    ImmutableArray<string> Render(DateTimeOffset now);
}

internal sealed record RunStatus(RunId Id, string Kind, string Folder, string LogPath, LaunchPlan? Plan,
    RunLogScan Log, RunState State, DateTimeOffset? LastOutputAt) : IRunStatus
{
    internal static readonly TimeSpan LeaseAttachMargin = TimeSpan.FromMinutes(3);

    public static RunStatus Decide(RunId id, string kind, string folder, string logPath, bool finalized, LaunchPlan? plan,
        RunLogScan log, bool? runnerAlive, WorkerStop? receiptStop, string? rating, DateTimeOffset? lastOutputAt)
    {
        RunState state = (finalized, runnerAlive, receiptStop) switch
        {
            (true, _, _) when log.FailureDiagnostic is { } diagnostic => new RunState.Failed(diagnostic),
            (true, _, _) => new RunState.Finished(log.Ending ?? rating
                ?? (kind == "sprt" ? "no SPRT decision before the round limit" : "no result recorded in run.log")),
            (_, true, _) when plan is not null => log.GameCap is null
                ? new RunState.Preparing(plan.Runner.Id)
                : new RunState.Playing(plan.Runner.Id),
            (_, _, WorkerStop.Canceled) => new RunState.Stopped("canceled"),
            (_, _, WorkerStop.Failed) => new RunState.Stopped("the worker failed and the runner exited before finalizing"),
            (_, false, _) => new RunState.Stopped("runner exited without a result"),
            _ => new RunState.Unknown()
        };
        return new RunStatus(id, kind, folder, logPath, plan, log, state, lastOutputAt);
    }

    public ImmutableArray<string> Render(DateTimeOffset now)
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        lines.Add($"{Kind} {Id}: {Headline(now)}");
        Row("target", Plan is null ? "unknown" : Target(Plan));
        Row("settings", Plan is null ? "unknown" : Settings(Plan));
        var cap = Log.GameCap ?? Plan?.GameCap;
        Row("games", cap is { } total
            ? Invariant($"{Log.GamesFinished} of {total} ({100.0 * Log.GamesFinished / total:0.0}%)")
            : Invariant($"{Log.GamesFinished}"));
        if (Log.Elo is { } elo)
            Row("elo", elo);
        if (Log.Llr is { } llr)
            Row("llr", llr);
        if (State is RunState.Playing && cap is { } games && Log.GamesStartedAt is { } started && Log.GamesFinished > 0 && now > started)
        {
            var perMinute = Log.GamesFinished / (now - started).TotalMinutes;
            var remaining = TimeSpan.FromMinutes(Math.Max(0, games - Log.GamesFinished) / perMinute);
            var pace = perMinute.ToString(perMinute >= 10 ? "0" : "0.#", CultureInfo.InvariantCulture);
            Row("eta", $"{DurationText.Format(remaining)} at {pace} games/min, to the game cap{(Kind == "sprt" ? " (an SPRT can stop sooner)" : "")}");
            if (Plan?.Target.LeaseSeconds is { } lease && now + remaining > Plan.PlannedAt + TimeSpan.FromSeconds(lease) - LeaseAttachMargin)
                Row("warning", "at this pace the lease ends before the game cap");
        }

        if (State is not (RunState.Preparing or RunState.Playing) && Log.Leased && !Log.Terminated)
            Row("warning", "the remote machine may still be running; check just remote status");
        Row("folder", Folder);
        Row("follow", $"tail -f {LogPath}");
        return lines.ToImmutable();

        void Row(string label, string value) => lines.Add($"  {label + ":",-10}{value}");
    }

    private string Headline(DateTimeOffset now) => State switch
    {
        RunState.Preparing preparing => $"preparing (runner pid {preparing.RunnerPid}, {LastOutput(now)})",
        RunState.Playing playing => $"playing (runner pid {playing.RunnerPid}, {LastOutput(now)})",
        RunState.Finished finished => $"finished: {finished.Result}",
        RunState.Failed failed => $"failed: {failed.Diagnostic}",
        RunState.Stopped stopped => $"stopped: {stopped.Reason}",
        _ => $"unknown: no plan.json (run predates launch plans), {LastOutput(now)}"
    };

    private string LastOutput(DateTimeOffset now) =>
        LastOutputAt is { } at ? $"last output {DurationText.Format(now - at)} ago" : "no output yet";

    private static string Target(LaunchPlan plan) => plan.Target is { LeaseSeconds: { } lease } target
        ? Invariant($"remote {target.Key}, {target.Cores} cores, lease limit {DurationText.Format(TimeSpan.FromSeconds(lease))}")
        : Invariant($"local, {plan.Target.Cores} cores");

    private static string Settings(LaunchPlan plan)
    {
        var threads = plan.EngineThreads == 1 ? "thread" : "threads";
        return Invariant(
            $"tc {plan.TimeControl}, {plan.EngineThreads} {threads}, {plan.HashMegabytes} MB hash, concurrency {plan.Concurrency}, {plan.OpeningBook.File}");
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
