using DotMake.CommandLine;
using Veloce.Runner.Ponder;

namespace Veloce.Runner.Commands;

[CliCommand(Name = PonderRelay.CommandName, Parent = typeof(RootCommand), Hidden = true)]
internal sealed class PonderProxyCommand(TimeProvider time)
{
    [CliArgument(Required = true)]
    public string Engine { get; set; } = "";

    public async Task<int> RunAsync(CliContext context)
    {
        var gui = new StreamReader(Console.OpenStandardInput());
        await using var guiOutput = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true, NewLine = "\n" };
        return await PonderRelay.RunAsync(Engine, gui, guiOutput, time, context.CancellationToken);
    }
}
