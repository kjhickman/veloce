using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "__execute", Parent = typeof(RootCommand), Hidden = true)]
internal sealed class ImageWorkerCommand(IRemoteWorkerProtocol protocol)
{
    [CliArgument(Required = true)]
    public string RunId { get; set; } = "";

    public Task<int> RunAsync(CliContext context) =>
        protocol.ExecuteAsync(Domain.RunId.Parse(RunId), CommandOutput.Stream(context), context.CancellationToken);
}
