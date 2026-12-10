using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Veloce.Runner.Domain;

internal sealed record LaunchSource(string Commit, string Tree);

internal sealed record LaunchSprt(SprtMode Mode, decimal Elo0, decimal Elo1, decimal Alpha, decimal Beta);

internal sealed record LaunchTarget(string Key, int Cores, int? LeaseSeconds, decimal? WorstCaseUsd)
{
    [JsonIgnore]
    public bool IsRemote => LeaseSeconds is not null;
}

internal sealed record RunnerProcess(int Id, DateTimeOffset StartedAt)
{
    private static readonly TimeSpan StartTimeTolerance = TimeSpan.FromSeconds(1);

    public static RunnerProcess Current()
    {
        using var self = Process.GetCurrentProcess();
        return new RunnerProcess(self.Id, new DateTimeOffset(self.StartTime).ToUniversalTime());
    }

    public bool IsAlive()
    {
        try
        {
            using var process = Process.GetProcessById(Id);
            return !process.HasExited && (new DateTimeOffset(process.StartTime) - StartedAt).Duration() < StartTimeTolerance;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }
}

internal sealed record LaunchPlan(
    int SchemaVersion,
    string RunId,
    DateTimeOffset PlannedAt,
    RunnerProcess Runner,
    LaunchSource Candidate,
    bool Dirty,
    LaunchSource? Baseline,
    ImmutableArray<string> CandidateCommits,
    ImmutableArray<string> BaselineCommits,
    LaunchSprt? Sprt,
    ImmutableArray<string> Opponents,
    int Rounds,
    int GameCap,
    string TimeControl,
    int EngineThreads,
    int HashMegabytes,
    int Concurrency,
    bool ConcurrencyAuto,
    string Book,
    LaunchTarget Target)
{
    public const string FileName = "plan.json";
    public const int CurrentSchemaVersion = 1;
    private const int ShownCommits = 20;

    [JsonIgnore]
    public string Kind => Sprt is not null ? "sprt" : Opponents.IsEmpty ? "match" : "gauntlet";

    [JsonIgnore]
    public OpeningBook OpeningBook => OpeningBook.ParseToken(Book);

    public static LaunchPlan Create(RunId id, DateTimeOffset now, RunnerProcess runner, MatchPlan plan, Target target,
        string targetKey, int cores, bool concurrencyAuto, LaunchSource candidate, bool dirty, LaunchSource? baseline,
        ImmutableArray<string> candidateCommits, ImmutableArray<string> baselineCommits)
    {
        LaunchSprt? sprt = null;
        ImmutableArray<string> opponents = [];
        switch (plan)
        {
            case MatchPlan.HeadToHead headToHead:
                ArgumentNullException.ThrowIfNull(baseline);
                if (headToHead.Sprt is { } bounds)
                    sprt = new LaunchSprt(bounds.Mode, bounds.Elo0, bounds.Elo1, bounds.Alpha, bounds.Beta);
                break;
            case MatchPlan.Gauntlet gauntlet:
                baseline = null;
                candidateCommits = [];
                baselineCommits = [];
                opponents = [.. gauntlet.Roster.Engines.Select(opponent => opponent.PgnName)];
                break;
        }

        var launchTarget = target.Match(
            local: _ => new LaunchTarget(targetKey, cores, null, null),
            remote: remote => new LaunchTarget(targetKey, cores, remote.Spec.LeaseSeconds, remote.Spec.WorstCaseUsd));
        var schedule = plan.Schedule;
        return new LaunchPlan(CurrentSchemaVersion, id.Value, now, runner, candidate, dirty, baseline,
            candidateCommits.IsDefault ? [] : candidateCommits, baselineCommits.IsDefault ? [] : baselineCommits,
            sprt, opponents, schedule.Rounds, plan.GameCap, schedule.TimeControl.Value, schedule.EngineThreads,
            schedule.HashMegabytes, schedule.Concurrency, concurrencyAuto, plan.Book.Token, launchTarget);
    }

    public ImmutableArray<string> Render()
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        lines.Add($"Launch plan: {Kind} {RunId}");
        Row("candidate", Dirty ? $"{Candidate.Commit} + uncommitted worktree files" : Candidate.Commit);
        if (Baseline is null)
        {
            Row("baseline", "none (gauntlet)");
        }
        else
        {
            Row("baseline", Baseline.Commit);
            Row("commits", CandidateCommits.IsEmpty ? "none over baseline in engine inputs" : Invariant($"{CandidateCommits.Length} over baseline in engine inputs"));
            CommitList(CandidateCommits);
            if (!BaselineCommits.IsEmpty)
            {
                Row("missing", BaselineCommits.Length == 1
                    ? "1 baseline commit in engine inputs is not in the candidate"
                    : Invariant($"{BaselineCommits.Length} baseline commits in engine inputs are not in the candidate"));
                CommitList(BaselineCommits);
            }
        }

        if (Sprt is { } sprt)
            Row("sprt", Invariant($"{sprt.Mode.ToString().ToLowerInvariant()}, elo0 {sprt.Elo0}, elo1 {sprt.Elo1}, alpha {sprt.Alpha}, beta {sprt.Beta}"));
        if (!Opponents.IsEmpty)
            Row("opponents", string.Join(", ", Opponents));
        Row("games", Opponents.IsEmpty
            ? Invariant($"up to {GameCap} ({Rounds} opening pairs)")
            : Invariant($"up to {GameCap} ({Rounds} opening pairs x {Opponents.Length} opponents)"));
        Row("threads", Invariant($"{EngineThreads} per engine"));
        Row("hash", Invariant($"{HashMegabytes} MB"));
        Row("tc", TimeControl);
        Row("concurrency", ConcurrencyAuto ? Invariant($"{Concurrency} (auto)") : Invariant($"{Concurrency}"));
        Row("book", OpeningBook.Describe());
        Row("target", Target.IsRemote ? Invariant($"remote {Target.Key}, {Target.Cores} cores") : Invariant($"local, {Target.Cores} cores"));
        if (Target.LeaseSeconds is { } lease)
            Row("lease limit", Invariant($"{DurationText.Format(TimeSpan.FromSeconds(lease))} (worst-case cost ${Target.WorstCaseUsd:0.00})"));

        return lines.ToImmutable();

        void Row(string label, string value) => lines.Add($"  {label + ":",-13}{value}");

        void CommitList(ImmutableArray<string> commits)
        {
            foreach (var commit in commits.Take(ShownCommits))
                lines.Add($"    {commit}");
            if (commits.Length > ShownCommits)
                lines.Add(Invariant($"    … and {commits.Length - ShownCommits} more"));
        }
    }

    public void Write(string directory)
    {
        var path = Path.Combine(directory, FileName);
        var partial = path + ".partial";
        using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
            JsonSerializer.Serialize(stream, this, StrictJson.Options);

        File.Move(partial, path);
    }

    public static LaunchPlan? Read(string directory, RunId id)
    {
        try
        {
            using var stream = File.OpenRead(Path.Combine(directory, FileName));
            return JsonSerializer.Deserialize<LaunchPlan>(stream, StrictJson.Options) is { } plan && plan.IsValidFor(id) ? plan : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private bool IsValidFor(RunId id)
    {
        if (SchemaVersion != CurrentSchemaVersion || RunId != id.Value
            || CandidateCommits.IsDefault || BaselineCommits.IsDefault || Opponents.IsDefault
            || CandidateCommits.Contains(null!) || BaselineCommits.Contains(null!) || Opponents.Contains(null!)
            || Rounds < 1 || GameCap < 1 || EngineThreads < 1 || HashMegabytes < 1 || Concurrency < 1 || Target.Cores < 1
            || (Baseline is null) == Opponents.IsEmpty || (Sprt is not null && Baseline is null)
            || (Target.LeaseSeconds is null) != (Target.WorstCaseUsd is null))
            return false;

        try
        {
            _ = OpeningBook;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

internal static class DurationText
{
    public static string Format(TimeSpan span)
    {
        var seconds = (long)Math.Max(0, Math.Round(span.TotalSeconds));
        return seconds switch
        {
            < 60 => string.Create(CultureInfo.InvariantCulture, $"{seconds}s"),
            < 3600 => string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}m {seconds % 60:00}s"),
            < 86_400 => string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600}h {seconds / 60 % 60:00}m"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{seconds / 86_400}d {seconds / 3600 % 24}h")
        };
    }
}
