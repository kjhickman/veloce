using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;

namespace Veloce.Runner.Commands;

internal abstract class HeadToHeadOptions(IRemoteProvider remote) : TournamentOptions(remote)
{
    [CliOption(Name = "--book", Required = false,
        Description = "Opening book ID or file name pinned in the runner catalog (default: " + OpeningBooks.SprtDefaultId + ")")]
    public string? Book { get; set; }

    [CliOption(Name = "--ponder", Description = "Both engines ponder on the opponent's time behind the runner's ponder proxy (halves automatic concurrency)")]
    public bool Ponder { get; set; }

    protected RunRequest.HeadToHead BuildHeadToHead(int rounds, SprtRequest? sprt) =>
        new(Source, GetPlayOptions(rounds, "5+0.05", 16), GetTarget(), OpeningBooks.Find(Book), sprt, Ponder);
}
