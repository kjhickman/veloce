using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Speed;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "bench-speed", Parent = typeof(RootCommand),
    Description = "Compare candidate and baseline nps with the paired speed rule, locally or on a leased remote machine")]
internal sealed class BenchSpeedCommand(SpeedRunner runner, IRemoteProvider remote) : TargetOptions(remote)
{
    [CliArgument(Required = false, Arity = CliArgumentArity.ZeroOrOne, Description = "Paired runs (default: 9)")]
    public int Runs { get; set; } = SpeedRequest.DefaultRuns;

    [CliOption(Name = "--threads", Description = "Threads per engine. Above 1, each bench position is searched for a fixed movetime")]
    public int Threads { get; set; } = 1;

    public async Task<int> RunAsync(CliContext context)
    {
        await runner.RunAsync(BuildRequest(), CommandOutput.Stream(context), context.CancellationToken);
        return 0;
    }

    internal SpeedRequest.Compare BuildRequest() => new(SpeedWorkload.From(Threads), Runs, GetTarget(RemoteWorkload.Speed));
}

[CliCommand(Name = "profile", Parent = typeof(RootCommand),
    Description = "Profile bench search with EventPipe CPU sampling, locally or on a leased remote machine, and report the top methods")]
internal sealed class ProfileCommand(SpeedRunner runner, IRemoteProvider remote) : TargetOptions(remote)
{
    [CliArgument(Required = false, Arity = CliArgumentArity.ZeroOrOne, Description = "Bench depth (default: 12)")]
    public int Depth { get; set; } = SpeedRequest.DefaultProfileDepth;

    public async Task<int> RunAsync(CliContext context)
    {
        await runner.RunAsync(BuildRequest(), CommandOutput.Stream(context), context.CancellationToken);
        return 0;
    }

    internal SpeedRequest.Profile BuildRequest() => new(Depth, GetTarget(RemoteWorkload.Speed));
}
