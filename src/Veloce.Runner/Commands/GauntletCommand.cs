using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "gauntlet", Alias = "elo", Parent = typeof(RootCommand), Description = "Rate Veloce against CCRL opponents")]
internal sealed class GauntletCommand(TournamentRunner runner) : TournamentOptions
{
    [CliOption(Name = "--rounds", Description = "Opening pairs per opponent")]
    public int Rounds { get; set; } = 100;

    [CliOption(Name = "--roster", Required = false, Description = "Opponent roster JSON (default: tools/runner/engines.json)")]
    public string? Roster { get; set; }

    [CliOption(Name = "--opponents-dir", Required = false, Description = "Local opponent binaries (default: artifacts/runner/opponents)")]
    public string? OpponentsDirectory { get; set; }

    [CliOption(Name = "--engines", Required = false, AllowMultipleArgumentsPerToken = true, Description = "Select opponents by ID or exact PGN name")]
    public string[]? Engines { get; set; }

    [CliOption(Name = "--min-elo", Description = "Minimum Elo when selecting from the roster")]
    public decimal? MinElo { get; set; }

    [CliOption(Name = "--max-elo", Description = "Maximum Elo when selecting from the roster")]
    public decimal? MaxElo { get; set; }

    [CliOption(Name = "--loose-anchors", Description = "Use uncertainties from the roster as Ordo priors")]
    public bool LooseAnchors { get; set; }

    [CliOption(Name = "--simulations", Description = "Number of Ordo simulations")]
    public int Simulations { get; set; } = 1000;

    public async Task<int> RunAsync(CliContext context) => CommandOutput.Report(context,
        await runner.RunAsync(BuildRequest(), CommandOutput.Stream(context), context.CancellationToken));

    internal RunRequest.Gauntlet BuildRequest()
    {
        var target = GetTarget();
        if (target is Target.Fly && OpponentsDirectory is not null)
            throw new UsageException("--opponents-dir cannot be used with --fly.");

        var selection = new RosterSelection(Roster, OpponentsDirectory, Engines is null ? [] : [.. Engines], MinElo, MaxElo,
            LooseAnchors ? AnchorMode.Loose : AnchorMode.Fixed, Simulations);
        return new RunRequest.Gauntlet(Source, GetPlayOptions(Rounds), target, selection);
    }
}
