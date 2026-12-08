using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Aws;

internal sealed class AwsHosts(Ec2Leases leases, RemoteJobClient jobs) : IAwsHostProvider
{
    public IExecutionHost Resolve(Target.Aws target, Repository repo, OpeningBook book)
    {
        var pinned = RunnerImages.Resolve(repo, target.Image);
        pinned.RequireBook(book);
        var profile = new ExecutionProfile(RemoteLayout.EngineRid, target.Instance.PhysicalCores, $"aws:{AwsCli.Region}:{target.Instance.Name}",
            pinned.Image.Value);
        return new AwsHost(profile, target, pinned, leases, jobs);
    }
}

internal sealed class AwsHost(ExecutionProfile profile, Target.Aws target, PinnedImage pinned, Ec2Leases leases, RemoteJobClient jobs) : IExecutionHost
{
    public ExecutionProfile Profile { get; } = profile;

    public async Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, EvidenceFiles files, Action<RunLine> onLine, CancellationToken ct)
    {
        if (pinned.IsStale)
            onLine(new RunLine("Warning: The pinned runner AMI was built from different runner inputs. Run 'just aws-build-image' to update it.", true));

        using var bundle = await RemoteJobProtocol.PackAsync(job, ct);
        return await leases.WithInstanceAsync(new LeaseRequest(LeaseKind.Run, job.Id, target.Instance, pinned.Image, target.Lifetime, target.SshCidr),
            (instance, leaseCt) => jobs.RunAsync(instance.Ssh, bundle, files, instance.Lease.AttachDeadline, onLine, leaseCt), onLine, ct);
    }
}
