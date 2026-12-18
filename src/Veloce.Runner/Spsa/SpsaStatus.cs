using System.Collections.Immutable;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Spsa;

internal abstract record SpsaRunState
{
    private SpsaRunState() { }

    public sealed record Preparing(int RunnerPid) : SpsaRunState;
    public sealed record Tuning(int RunnerPid) : SpsaRunState;
    public sealed record Finished : SpsaRunState;
    public sealed record Failed(string Diagnostic) : SpsaRunState;
    public sealed record Stopped(string Reason) : SpsaRunState;
    public sealed record Unknown : SpsaRunState;
}

internal sealed record SpsaSessionActivity(long PairsApplied, DateTimeOffset? BatchesStartedAt, DateTimeOffset? LastBatchAt,
    bool Leased, bool Terminated, DateTimeOffset? LastOutputAt);

internal sealed record SpsaStatus(RunId Id, string Folder, string LogPath, SpsaPlan? Plan, SpsaSession? Session, SpsaProgress? Progress,
    SpsaSessionActivity Activity, SpsaRunState State) : IRunStatus
{
    public static SpsaStatus Read(SpsaRunFolder folder)
    {
        var plan = folder.ReadPlan();
        var session = folder.ReadSession();
        if (plan is null || session is null)
            return new SpsaStatus(folder.Id, folder.Root, folder.LogPath, plan, session, null,
                new SpsaSessionActivity(0, null, null, false, false, null), new SpsaRunState.Unknown());

        var journal = folder.ReadJournal();
        var progress = SpsaProgress.From(plan, journal);
        var own = journal.Where(entry => entry.Session == session.Number).ToList();
        var (log, lastOutputAt) = folder.ScanSessionLog(session);
        var activity = new SpsaSessionActivity(own.Sum(entry => (long)(entry.Batch?.Pairs ?? 0)), own.FirstOrDefault()?.At,
            own.LastOrDefault(entry => entry.Batch is not null)?.At, log.Leased, log.Terminated, lastOutputAt);
        return new SpsaStatus(folder.Id, folder.Root, folder.LogPath, plan, session, progress, activity,
            Decide(session, progress.PairsApplied, session.Runner.IsAlive(), own.Count > 0));
    }

    internal static SpsaRunState Decide(SpsaSession session, long pairsApplied, bool runnerAlive, bool batchesStarted) => session.End switch
    {
        { Stop: SpsaStop.Failed } end => new SpsaRunState.Failed(end.Diagnostic ?? "no diagnostic recorded"),
        _ when pairsApplied >= session.PairCap => new SpsaRunState.Finished(),
        { Stop: SpsaStop.Canceled } => new SpsaRunState.Stopped("canceled"),
        { Stop: SpsaStop.LeaseEnding } => new SpsaRunState.Stopped("the lease was ending"),
        null when runnerAlive => batchesStarted ? new SpsaRunState.Tuning(session.Runner.Id) : new SpsaRunState.Preparing(session.Runner.Id),
        _ => new SpsaRunState.Stopped("the runner exited without recording why")
    };

    public static string ResumeCommand(RunId id, LaunchTarget target) => $"just spsa resume {id}{(target.IsRemote ? " --remote" : "")}";

    public static IEnumerable<string> Values(SpsaPlan plan, ImmutableArray<double> theta)
    {
        var rounded = SpsaMath.Rounded(plan.Parameters, theta);
        var width = plan.Parameters.Max(parameter => parameter.Name.Length);
        return plan.Parameters.Select((parameter, i) => string.Create(CultureInfo.InvariantCulture,
            $"{parameter.Name.PadRight(width)}  {rounded[i]} ({theta[i]:0.00}, start {parameter.Start}, range {parameter.Min}..{parameter.Max})"));
    }

    public ImmutableArray<string> Render(DateTimeOffset now)
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        lines.Add($"{SpsaRunFolder.Kind} {Id}: {Headline(now)}");
        if (Plan is not null && Session is not null && Progress is not null)
        {
            var games = 2 * Progress.PairsApplied;
            var cap = 2 * Session.PairCap;
            var score = Progress.TotalScore;
            Row("target", Invariant($"{Target(Session.Target)} (session {Session.Number})"));
            Row("settings", Invariant(
                $"tc {Plan.TimeControl}, {SpsaBatch.EngineThreads} thread, {Plan.HashMegabytes} MB hash, concurrency {Session.Concurrency}, batches of {Plan.BatchPairs} pairs, {Plan.OpeningBook.File}"));
            Row("games", Invariant($"{games} of {cap} ({100.0 * games / cap:0.0}%)"));
            Row("score", Invariant($"plus {score.Wins} W, {score.Losses} L, {score.Draws} D"));
            if (State is SpsaRunState.Tuning && Activity is { PairsApplied: > 0, BatchesStartedAt: { } started } && now > started)
            {
                var perMinute = 2 * Activity.PairsApplied / (now - started).TotalMinutes;
                var remaining = TimeSpan.FromMinutes(Math.Max(0, cap - games) / perMinute);
                var pace = perMinute.ToString(perMinute >= 10 ? "0" : "0.#", CultureInfo.InvariantCulture);
                Row("eta", $"{DurationText.Format(remaining)} at {pace} games/min");
                if (Session.Target.LeaseSeconds is { } lease && now + remaining > Session.StartedAt + TimeSpan.FromSeconds(lease) - RunStatus.LeaseAttachMargin)
                    Row("warning", "at this pace the lease ends before the game cap; the tune will stop and can be resumed");
            }

            if (State is not (SpsaRunState.Preparing or SpsaRunState.Tuning) && Activity is { Leased: true, Terminated: false })
                Row("warning", "the remote machine may still be running; check just remote status");

            var label = "values";
            foreach (var value in Values(Plan, Progress.Theta))
            {
                Row(label, value);
                label = "";
            }

            if (State is SpsaRunState.Stopped or SpsaRunState.Failed)
                Row("resume", ResumeCommand(Id, Session.Target));
        }

        Row("folder", Folder);
        Row("follow", $"tail -f {LogPath}");
        return lines.ToImmutable();

        void Row(string label, string value) => lines.Add($"  {(label.Length == 0 ? "" : label + ":"),-10}{value}");
    }

    private string Headline(DateTimeOffset now) => State switch
    {
        SpsaRunState.Preparing preparing => $"preparing (runner pid {preparing.RunnerPid}, "
            + (Activity.LastOutputAt is { } at ? $"last output {DurationText.Format(now - at)} ago)" : "no output yet)"),
        SpsaRunState.Tuning tuning => $"tuning (runner pid {tuning.RunnerPid}, "
            + (Activity.LastBatchAt is { } at ? $"last batch {DurationText.Format(now - at)} ago)" : "no batch finished yet)"),
        SpsaRunState.Finished => "finished: the tune reached its game cap",
        SpsaRunState.Failed failed => $"failed: {failed.Diagnostic}",
        SpsaRunState.Stopped stopped => $"stopped: {stopped.Reason}",
        _ => "unknown: no readable plan.json and session.json"
    };

    private static string Target(LaunchTarget target) => target.LeaseSeconds is { } lease
        ? Invariant($"remote {target.Key}, {target.Cores} cores, lease limit {DurationText.Format(TimeSpan.FromSeconds(lease))}")
        : Invariant($"local, {target.Cores} cores");

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
