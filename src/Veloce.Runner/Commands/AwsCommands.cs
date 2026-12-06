using System.Globalization;
using DotMake.CommandLine;
using Veloce.Runner.Aws;
using Veloce.Runner.Domain;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "aws", Parent = typeof(RootCommand), Description = "Manage the runner AMI and runner-owned EC2 resources")]
internal sealed class AwsCommand;

[CliCommand(Name = "build-image", Parent = typeof(AwsCommand), Description = "Bake the runner AMI in " + AwsCli.Region + " and pin it locally")]
internal sealed class AwsBuildImageCommand(RunnerImages images, EngineSources sources)
{
    [CliOption(Name = "--ssh-cidr", Required = false, Description = "IPv4 CIDR allowed to SSH (defaults to your public address with /32)")]
    public string? SshCidr { get; set; }

    public async Task<int> RunAsync(CliContext context)
    {
        var ct = context.CancellationToken;
        var cidr = SshCidr is null ? null : Domain.SshCidr.Parse(SshCidr);
        var repo = await sources.FindRepositoryAsync(Environment.CurrentDirectory, ct);
        var image = await images.BuildAsync(repo, cidr, CommandOutput.Stream(context), ct);
        context.Output.WriteLine(image.Value);
        return 0;
    }
}

[CliCommand(Name = "status", Parent = typeof(AwsCommand), Description = "List runner-owned EC2 instances and leftover resources")]
internal sealed class AwsStatusCommand(Ec2Leases leases)
{
    public async Task<int> RunAsync(CliContext context)
    {
        foreach (var resource in await leases.StatusAsync(context.CancellationToken))
            context.Output.WriteLine(Describe(resource));

        return 0;
    }

    internal static string Describe(ManagedResource resource) => string.Join(' ', new[]
    {
        resource.Kind.ToString(), resource.Id, resource.Name == resource.Id ? "" : resource.Name, resource.State, resource.Detail,
        resource.Lease?.Deadline.ToString("O", CultureInfo.InvariantCulture) ?? "unknown-deadline"
    }.Where(value => value.Length > 0));
}

[CliCommand(Name = "cleanup", Parent = typeof(AwsCommand), Description = "Terminate expired runner instances and remove expired leftovers")]
internal sealed class AwsCleanupCommand(Ec2Leases leases)
{
    [CliOption(Name = "--instance", Required = false, Description = "Terminate one runner-owned instance by ID")]
    public string? Instance { get; set; }

    [CliOption(Name = "--all", Description = "Terminate all runner-owned instances, including active ones")]
    public bool All { get; set; }

    [CliOption(Name = "--dry-run", Description = "Show what would be removed without changing anything")]
    public bool DryRun { get; set; }

    public async Task<int> RunAsync(CliContext context)
    {
        var removed = await leases.CleanupAsync(GetScope(), DryRun, context.CancellationToken);
        foreach (var resource in removed)
            context.Output.WriteLine($"{(DryRun ? "Would remove" : "Removed")} {AwsStatusCommand.Describe(resource)}");

        return 0;
    }

    internal CleanupScope GetScope() => (All, Instance) switch
    {
        (true, not null) => throw new UsageException("--all cannot be combined with --instance."),
        (true, null) => new CleanupScope.All(),
        (false, { } id) => new CleanupScope.One(InstanceId.Parse(id)),
        _ => new CleanupScope.Expired()
    };
}
