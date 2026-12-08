using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "sprt", Parent = typeof(RootCommand), Description = "Run an SPRT against the baseline branch")]
internal sealed class SprtCommand(TournamentRunner runner) : TournamentOptions
{
    [CliOption(Name = "--rounds", Description = "Maximum opening pairs")]
    public int Rounds { get; set; } = 10_000;

    [CliOption(Name = "--mode", AllowedValues = ["gain", "nonreg"], Description = "Test for a gain or for non-regression")]
    public string Mode { get; set; } = "gain";

    [CliOption(Name = "--elo0", Description = "Override the lower Elo bound")]
    public decimal? Elo0 { get; set; }

    [CliOption(Name = "--elo1", Description = "Override the upper Elo bound")]
    public decimal? Elo1 { get; set; }

    [CliOption(Name = "--no-reuse", Description = "Run a new match even if there is a reusable result")]
    public bool NoReuse { get; set; }

    public async Task<int> RunAsync(CliContext context) => CommandOutput.Report(context,
        await runner.RunAsync(BuildRequest(), CommandOutput.Stream(context), context.CancellationToken));

    internal RunRequest.HeadToHead BuildRequest()
    {
        var mode = Mode switch
        {
            "gain" => SprtMode.Gain,
            "nonreg" => SprtMode.Nonreg,
            _ => throw new UsageException($"Unknown SPRT mode '{Mode}'. Use gain or nonreg.")
        };

        return new RunRequest.HeadToHead(Source, GetPlayOptions(Rounds, "5+0.05", 16), GetTarget(), OpeningBooks.Sprt,
            new SprtRequest(SprtBounds.Create(mode, Elo0, Elo1), !NoReuse));
    }
}
