using System.Globalization;
using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "veloce-runner", Description = "Run Veloce SPRT matches and CCRL Elo gauntlets")]
internal sealed class RootCommand;

internal abstract class FlyAppOptions
{
    [CliOption(Name = "--app", Required = false, Description = "Fly app (default: veloce-runner)")]
    public string? App { get; set; }

    [CliOption(Name = "--org", Required = false, Description = "Fly organization (default: personal)")]
    public string? Org { get; set; }

    internal FlyApp GetApp() => new(Org ?? "personal", App ?? "veloce-runner");
}

internal abstract class TournamentOptions : FlyAppOptions
{
    [CliOption(Name = "--dirty", Description = "Use tracked and non-ignored worktree files")]
    public bool Dirty { get; set; }

    [CliOption(Name = "--engine-threads", Aliases = ["--threads"], Description = "Threads per engine")]
    public int EngineThreads { get; set; } = 1;

    [CliOption(Name = "--concurrency", Description = "Parallel games (0 selects automatically)")]
    public int Concurrency { get; set; }

    [CliOption(Name = "--tc", Required = false, Description = "Time control in fastchess notation (default: 5+0.05 for SPRT, 10+0.1 for gauntlet)")]
    public string? TimeControl { get; set; }

    [CliOption(Name = "--fly", Description = "Run on an ephemeral Fly Machine")]
    public bool Fly { get; set; }

    [CliOption(Name = "--region", Required = false, Description = "Fly region (default: iad)")]
    public string? Region { get; set; }

    [CliOption(Name = "--vm-size", Required = false, Description = "Fly VM preset (default: performance-16x)")]
    public string? VmSize { get; set; }

    [CliOption(Name = "--image", Required = false, Description = "Immutable Fly image reference")]
    public string? Image { get; set; }

    [CliOption(Name = "--max-seconds", Description = "Fly watchdog in seconds (default: 43200)")]
    public int? MaxSeconds { get; set; }

    protected SourcePolicy Source => Dirty ? SourcePolicy.Dirty : SourcePolicy.Clean;

    protected PlayOptions GetPlayOptions(int rounds, string defaultTimeControl) =>
        PlayOptions.Create(TimeControl ?? defaultTimeControl, rounds, EngineThreads, Concurrency);

    protected Target GetTarget()
    {
        if (Fly)
            return new Target.Fly(GetApp(), new FlyVm(VmSize ?? "performance-16x", Region ?? "iad"),
                Image is null ? null : new ImageDigest(Image), MaxSeconds ?? 43_200);

        if (App is not null || Org is not null || Region is not null || VmSize is not null || Image is not null || MaxSeconds is not null)
            throw new UsageException("--app, --org, --region, --vm-size, --image and --max-seconds require --fly.");

        return new Target.Local();
    }
}

internal static class CommandOutput
{
    public static Action<RunLine> Stream(CliContext context) => line =>
        (line.IsError ? context.Error : context.Output).WriteLine(line.Text);

    public static int Report(CliContext context, RunOutcome outcome)
    {
        switch (outcome)
        {
            case RunOutcome.Decided { Reused: false } decided:
                context.Output.WriteLine(ResultRun.DecisionLine(decided.Decision));
                break;
            case RunOutcome.Inconclusive:
                context.Output.WriteLine("SPRT reached the round limit without a decision.");
                break;
            case RunOutcome.Rated rated:
                var rating = rated.Veloce;
                var error = rating.Error is { } value ? string.Create(CultureInfo.InvariantCulture, $" ± {value}") : "";
                context.Output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Veloce: {rating.Elo}{error} Elo in {rating.Played} games."));
                context.Output.WriteLine($"Ordo report: {new EvidenceFiles(rated.ResultDirectory).RatingsText}");
                break;
            case RunOutcome.Failed failed:
                context.Error.WriteLine(failed.Diagnostic);
                return 1;
        }

        return 0;
    }
}
