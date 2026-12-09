using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "remote", Parent = typeof(RootCommand), Description = "Manage the remote runner image and runner-owned remote resources")]
internal sealed class RemoteCommand;

[CliCommand(Name = "build-image", Parent = typeof(RemoteCommand), Description = "Bake the remote runner image and pin it locally")]
internal sealed class RemoteBuildImageCommand(IRemoteProvider remote, EngineSources sources)
{
    [CliOption(Name = "--ssh-cidr", Required = false, Description = "IPv4 CIDR allowed to SSH (defaults to your public address with /32)")]
    public string? SshCidr { get; set; }

    public async Task<int> RunAsync(CliContext context)
    {
        var ct = context.CancellationToken;
        var cidr = SshCidr is null ? null : Domain.SshCidr.Parse(SshCidr);
        var repo = await sources.FindRepositoryAsync(Environment.CurrentDirectory, ct);
        context.Output.WriteLine(await remote.BuildImageAsync(repo, cidr, CommandOutput.Stream(context), ct));
        return 0;
    }
}

[CliCommand(Name = "status", Parent = typeof(RemoteCommand), Description = "List runner-owned remote machines and leftover resources")]
internal sealed class RemoteStatusCommand(IRemoteProvider remote)
{
    public async Task<int> RunAsync(CliContext context)
    {
        foreach (var resource in await remote.StatusAsync(context.CancellationToken))
            context.Output.WriteLine(resource.Describe());

        return 0;
    }
}

[CliCommand(Name = "cleanup", Parent = typeof(RemoteCommand), Description = "Terminate expired runner machines and remove expired leftovers")]
internal sealed class RemoteCleanupCommand(IRemoteProvider remote)
{
    [CliOption(Name = "--instance", Required = false, Description = "Terminate one runner-owned instance by ID")]
    public string? Instance { get; set; }

    [CliOption(Name = "--all", Description = "Terminate all runner-owned instances, including active ones")]
    public bool All { get; set; }

    [CliOption(Name = "--dry-run", Description = "Show what would be removed without changing anything")]
    public bool DryRun { get; set; }

    public async Task<int> RunAsync(CliContext context)
    {
        var removed = await remote.CleanupAsync(GetScope(), DryRun, context.CancellationToken);
        foreach (var resource in removed)
            context.Output.WriteLine($"{(DryRun ? "Would remove" : "Removed")} {resource.Describe()}");

        return 0;
    }

    internal RemoteCleanup GetScope() => (All, Instance) switch
    {
        (true, not null) => throw new UsageException("--all cannot be combined with --instance."),
        (true, null) => new RemoteCleanup.All(),
        (false, { } id) => new RemoteCleanup.One(id),
        _ => new RemoteCleanup.Expired()
    };
}
