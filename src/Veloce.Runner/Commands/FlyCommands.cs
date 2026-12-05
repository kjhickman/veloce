using System.Globalization;
using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "fly", Parent = typeof(RootCommand), Description = "Manage Fly runner images and Machines")]
internal sealed class FlyCommand;

[CliCommand(Name = "build-image", Parent = typeof(FlyCommand), Description = "Build and push a Fly runner image")]
internal sealed class BuildImageCommand(IFlyAdmin fly, EngineSources sources) : FlyAppOptions
{
    [CliOption(Name = "--tag", Description = "Tag for the published image")]
    public string Tag { get; set; } = "runner";

    [CliOption(Name = "--remote", Description = "Use a Fly remote builder instead of local Docker")]
    public bool Remote { get; set; }

    public async Task<int> RunAsync(CliContext context)
    {
        var ct = context.CancellationToken;
        var app = GetApp();
        var repo = await sources.FindRepositoryAsync(Environment.CurrentDirectory, ct);
        var image = await fly.BuildImageAsync(repo, app, Tag, Remote, CommandOutput.Stream(context), ct);
        context.Output.WriteLine(image.Reference);
        return 0;
    }
}

[CliCommand(Name = "status", Parent = typeof(FlyCommand), Description = "List runner-owned Fly Machines")]
internal sealed class FlyStatusCommand(IFlyAdmin fly) : FlyAppOptions
{
    public async Task<int> RunAsync(CliContext context)
    {
        var machines = await fly.StatusAsync(GetApp(), context.CancellationToken);
        foreach (var machine in machines)
            context.Output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{machine.Id} {machine.Name} {machine.State} {machine.Region} {machine.Deadline:O}"));

        return 0;
    }
}

[CliCommand(Name = "cleanup", Parent = typeof(FlyCommand), Description = "Clean up runner-owned Fly Machines")]
internal sealed class FlyCleanupCommand(IFlyAdmin fly) : FlyAppOptions
{
    [CliOption(Name = "--machine", Required = false, Description = "Clean up one runner-owned Machine by ID")]
    public string? Machine { get; set; }

    [CliOption(Name = "--all", Description = "Clean up all runner-owned Machines, including active ones")]
    public bool All { get; set; }

    [CliOption(Name = "--dry-run", Description = "Show what would be destroyed without changing anything")]
    public bool DryRun { get; set; }

    public async Task<int> RunAsync(CliContext context)
    {
        if (All && Machine is not null)
            throw new UsageException("--all cannot be combined with --machine.");

        var machines = await fly.CleanupAsync(GetApp(), Machine, All, DryRun, context.CancellationToken);
        foreach (var machine in machines)
            context.Output.WriteLine($"{(DryRun ? "Would destroy" : "Destroyed")} {machine.Id} {machine.Name}");

        return 0;
    }
}
