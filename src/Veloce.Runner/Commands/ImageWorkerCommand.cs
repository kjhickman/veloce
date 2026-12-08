using DotMake.CommandLine;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "__execute", Parent = typeof(RootCommand), Hidden = true)]
internal sealed class ImageWorkerCommand(IRemoteWorkerProtocol protocol)
{
    [CliArgument(Required = true)]
    public string RunId { get; set; } = "";

    public Task<int> RunAsync(CliContext context) =>
        protocol.ExecuteAsync(Domain.RunId.Parse(RunId), CommandOutput.Stream(context), context.CancellationToken);
}

[CliCommand(Name = "__install-books", Parent = typeof(RootCommand), Hidden = true)]
internal sealed class ImageBooksCommand(OpeningBookStore books)
{
    public async Task<int> RunAsync(CliContext context)
    {
        await books.InstallAllAsync(RemoteLayout.BooksDirectory(), CommandOutput.Stream(context), context.CancellationToken);
        return 0;
    }
}
