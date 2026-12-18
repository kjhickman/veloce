using DotMake.CommandLine;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "status", Parent = typeof(RootCommand), Description = "Show progress of the newest run or a run id")]
internal sealed class StatusCommand(EngineSources sources, ResultStore results, TimeProvider time)
{
    [CliArgument(Required = false, Arity = CliArgumentArity.ZeroOrOne, Description = "Run ID, for example 20261210-171204-5be1a9c2 (default: the newest sprt, match, gauntlet or spsa)")]
    public string? RunId { get; set; } = null;

    public async Task<int> RunAsync(CliContext context)
    {
        var ct = context.CancellationToken;
        var id = RunId is null ? null : Domain.RunId.Parse(RunId);
        var repo = await sources.FindRepositoryAsync(Environment.CurrentDirectory, ct);
        var status = await results.ReadStatusAsync(repo, id, ct);
        foreach (var line in status.Render(time.GetUtcNow()))
            context.Output.WriteLine(line);

        return 0;
    }
}
