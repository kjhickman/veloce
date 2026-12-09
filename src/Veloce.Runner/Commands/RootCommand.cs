using System.Globalization;
using DotMake.CommandLine;
using Veloce.Runner.Aws;
using Veloce.Runner.Domain;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "veloce-runner", Description = "Run Veloce SPRT matches and CCRL Elo gauntlets")]
internal sealed class RootCommand;

internal abstract class TournamentOptions
{
    [CliOption(Name = "--dirty", Description = "Use tracked and non-ignored worktree files")]
    public bool Dirty { get; set; }

    [CliOption(Name = "--engine-threads", Aliases = ["--threads"], Description = "Threads per engine")]
    public int EngineThreads { get; set; } = 1;

    [CliOption(Name = "--concurrency", Description = "Parallel games (0 selects automatically)")]
    public int Concurrency { get; set; }

    [CliOption(Name = "--tc", Required = false, Description = "Time control in fastchess notation (default: 5+0.05 for sprt and match; for gauntlet, CCRL Blitz 2'+1\" scaled to a calibrated EC2 instance type, otherwise required)")]
    public string? TimeControl { get; set; }

    [CliOption(Name = "--hash", Required = false, Description = "Hash table size in MB (default: 16 for sprt and match, 256 for gauntlet)")]
    public int? Hash { get; set; }

    [CliOption(Name = "--aws", Description = "Run on an on-demand EC2 instance in " + AwsCli.Region)]
    public bool Aws { get; set; }

    [CliOption(Name = "--instance-type", Required = false, Description = "EC2 instance type (default: " + Ec2InstanceType.DefaultName + ")")]
    public string? InstanceType { get; set; }

    [CliOption(Name = "--ami", Required = false, Description = "Runner AMI ID (defaults to the image pinned by 'just aws-build-image')")]
    public string? Ami { get; set; }

    [CliOption(Name = "--max-seconds", Description = "EC2 lease lifetime, 300 to 43200 seconds (default: 14400)")]
    public int? MaxSeconds { get; set; }

    [CliOption(Name = "--ssh-cidr", Required = false, Description = "IPv4 CIDR allowed to SSH (defaults to your public address with /32)")]
    public string? SshCidr { get; set; }

    protected SourcePolicy Source => Dirty ? SourcePolicy.Dirty : SourcePolicy.Clean;

    protected PlayOptions GetPlayOptions(int rounds, string defaultTimeControl, int defaultHashMegabytes) =>
        PlayOptions.Create(TimeControl ?? defaultTimeControl, rounds, EngineThreads, Concurrency, Hash ?? defaultHashMegabytes);

    protected Target GetTarget()
    {
        if (Aws)
            return new Target.Aws(Ec2InstanceType.ForMatch(InstanceType), Ami is null ? null : AmiId.Parse(Ami),
                MaxSeconds is { } seconds ? LeaseLifetime.FromSeconds(seconds) : LeaseLifetime.Default,
                SshCidr is null ? null : Domain.SshCidr.Parse(SshCidr));

        if (InstanceType is not null || Ami is not null || MaxSeconds is not null || SshCidr is not null)
            throw new UsageException("--instance-type, --ami, --max-seconds and --ssh-cidr require --aws.");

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
