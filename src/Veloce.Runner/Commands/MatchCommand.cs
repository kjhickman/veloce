using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "match", Parent = typeof(RootCommand),
    Description = "Play a fixed number of opening pairs against the baseline branch with SPRT settings and no SPRT stop, and report nElo")]
internal sealed class MatchCommand(TournamentRunner runner, IRemoteProvider remote) : HeadToHeadOptions(remote)
{
    [CliOption(Name = "--rounds", Required = true, Description = "Opening pairs to play (games = 2 x rounds)")]
    public int Rounds { get; set; }

    public async Task<int> RunAsync(CliContext context) => CommandOutput.Report(context,
        await runner.RunAsync(BuildRequest(), CommandOutput.Stream(context), context.CancellationToken));

    internal RunRequest.HeadToHead BuildRequest() => BuildHeadToHead(Rounds, sprt: null);
}
