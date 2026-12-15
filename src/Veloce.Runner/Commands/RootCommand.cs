using System.Globalization;
using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "veloce-runner", Description = "Run Veloce SPRT matches, CCRL Elo gauntlets, speed comparisons and profiles")]
internal sealed class RootCommand;

internal abstract class TargetOptions(IRemoteProvider remote)
{
    [CliOption(Name = "--remote", Description = "Run on a leased remote machine (see docs/remote.md)")]
    public bool Remote { get; set; }

    [CliOption(Name = "--machine", Required = false, Description = "Remote machine type (default: the provider's default)")]
    public string? Machine { get; set; }

    [CliOption(Name = "--image", Required = false, Description = "Remote runner image ID (default: the image pinned by 'just remote build-image')")]
    public string? Image { get; set; }

    [CliOption(Name = "--max-seconds", Description = "Remote lease lifetime in seconds (default and limits set by the provider)")]
    public int? MaxSeconds { get; set; }

    [CliOption(Name = "--ssh-cidr", Required = false, Description = "IPv4 CIDR allowed to SSH (defaults to your public address with /32)")]
    public string? SshCidr { get; set; }

    protected Target GetTarget(RemoteWorkload workload = RemoteWorkload.Match)
    {
        if (Remote)
            return new Target.Remote(remote.ParseTarget(new RemoteTargetOptions(Machine, Image, MaxSeconds,
                SshCidr is null ? null : Domain.SshCidr.Parse(SshCidr), workload)));

        if (Machine is not null || Image is not null || MaxSeconds is not null || SshCidr is not null)
            throw new UsageException("--machine, --image, --max-seconds and --ssh-cidr require --remote.");

        return new Target.Local();
    }
}

internal abstract class TournamentOptions(IRemoteProvider remote) : TargetOptions(remote)
{
    [CliOption(Name = "--dirty", Description = "Use tracked and non-ignored worktree files")]
    public bool Dirty { get; set; }

    [CliOption(Name = "--engine-threads", Aliases = ["--threads"], Description = "Threads per engine")]
    public int EngineThreads { get; set; } = 1;

    [CliOption(Name = "--concurrency", Description = "Parallel games (0 selects automatically)")]
    public int Concurrency { get; set; }

    [CliOption(Name = "--tc", Required = false, Description = "Time control in fastchess notation (default: 5+0.05 for sprt and match; for gauntlet, CCRL Blitz 2'+1\" scaled to a calibrated remote machine, otherwise required)")]
    public string? TimeControl { get; set; }

    [CliOption(Name = "--hash", Required = false, Description = "Hash table size in MB (default: 16 for sprt and match, 256 for gauntlet)")]
    public int? Hash { get; set; }

    protected SourcePolicy Source => Dirty ? SourcePolicy.Dirty : SourcePolicy.Clean;

    protected PlayOptions GetPlayOptions(int rounds, string defaultTimeControl, int defaultHashMegabytes) =>
        PlayOptions.Create(TimeControl ?? defaultTimeControl, rounds, EngineThreads, Concurrency, Hash ?? defaultHashMegabytes);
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
            case RunOutcome.Measured measured:
                context.Output.WriteLine(measured.Stats.ResultLine());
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
