using Microsoft.Extensions.DependencyInjection;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Providers.Aws;

internal sealed record AwsSpec(Ec2InstanceType Instance, AmiId? Image, LeaseLifetime Lifetime, SshCidr? SshCidr) : RemoteSpec
{
    public override string MachineName => Instance.Name;
    public override int? CcrlBenchMilliseconds => Instance.LoadedStockfish10BenchMilliseconds;
    public override int LeaseSeconds => Lifetime.Seconds;
    public override decimal WorstCaseUsd => Instance.WorstCaseUsd(Lifetime);
}

internal sealed class AwsProvider(Ec2Leases leases, RunnerImages images, RemoteJobClient jobs) : IRemoteProvider
{
    public RemoteSpec ParseTarget(RemoteTargetOptions options) => new AwsSpec(Ec2InstanceType.ForMatch(options.Machine),
        options.Image is null ? null : AmiId.Parse(options.Image),
        options.MaxSeconds is { } seconds ? LeaseLifetime.FromSeconds(seconds) : LeaseLifetime.Default, options.SshCidr);

    public IExecutionHost Resolve(RemoteSpec spec, Repository repo, OpeningBook book)
    {
        var target = spec as AwsSpec ?? throw new ArgumentException("The AWS provider can only run a remote target it parsed.", nameof(spec));
        var pinned = RunnerImages.Resolve(repo, target.Image);
        pinned.RequireBook(book);
        var profile = new ExecutionProfile(RemoteLayout.EngineRid, target.Instance.PhysicalCores, $"aws:{AwsCli.Region}:{target.Instance.Name}",
            pinned.Image.Value);
        return new AwsHost(profile, target, pinned, leases, jobs);
    }

    public async Task<string> BuildImageAsync(Repository repo, SshCidr? sshCidr, Action<RunLine> onLine, CancellationToken ct) =>
        (await images.BuildAsync(repo, sshCidr, onLine, ct)).Value;

    public async Task<IReadOnlyList<RemoteResource>> StatusAsync(CancellationToken ct) =>
        [.. (await leases.StatusAsync(ct)).Select(ToRemote)];

    public async Task<IReadOnlyList<RemoteResource>> CleanupAsync(RemoteCleanup scope, bool dryRun, CancellationToken ct)
    {
        Ec2CleanupScope selection = scope switch
        {
            RemoteCleanup.All => new Ec2CleanupScope.All(),
            RemoteCleanup.One one => new Ec2CleanupScope.One(InstanceId.Parse(one.Instance)),
            _ => new Ec2CleanupScope.Expired()
        };
        return [.. (await leases.CleanupAsync(selection, dryRun, ct)).Select(ToRemote)];
    }

    private static RemoteResource ToRemote(ManagedResource resource) =>
        new(resource.Kind.ToString(), resource.Id, resource.Name, resource.State, resource.Detail, resource.Lease?.Deadline);
}

internal sealed class AwsHost(ExecutionProfile profile, AwsSpec target, PinnedImage pinned, Ec2Leases leases, RemoteJobClient jobs) : IExecutionHost
{
    public ExecutionProfile Profile { get; } = profile;

    public async Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, EvidenceFiles files, Action<RunLine> onLine, CancellationToken ct)
    {
        if (pinned.IsStale)
            onLine(new RunLine("Warning: The pinned runner AMI was built from different runner inputs. Run 'just remote build-image' to update it.", true));

        using var bundle = await RemoteJobProtocol.PackAsync(job, ct);
        return await leases.WithInstanceAsync(new LeaseRequest(LeaseKind.Run, job.Id, target.Instance, pinned.Image, target.Lifetime, target.SshCidr),
            (instance, leaseCt) => jobs.RunAsync(instance.Ssh, bundle, files, instance.Lease.AttachDeadline, onLine, leaseCt), onLine, ct);
    }
}

internal static class AwsProviderRegistration
{
    public static IServiceCollection AddAwsProvider(this IServiceCollection services) => services
        .AddSingleton<AwsCli>()
        .AddSingleton<Ec2Leases>()
        .AddSingleton<RunnerImages>()
        .AddSingleton<IRemoteProvider, AwsProvider>();
}
