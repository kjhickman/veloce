using DotMake.CommandLine;
using Veloce.Runner.Domain;

namespace Veloce.Runner.Commands;

internal abstract class HeadToHeadOptions : TournamentOptions
{
    [CliOption(Name = "--book", Required = false,
        Description = "Opening book ID or file name pinned in the runner catalog (default: " + OpeningBooks.SprtDefaultId + ")")]
    public string? Book { get; set; }

    protected RunRequest.HeadToHead BuildHeadToHead(int rounds, SprtRequest? sprt) =>
        new(Source, GetPlayOptions(rounds, "5+0.05", 16), GetTarget(), OpeningBooks.Find(Book), sprt);
}
