using System.Text.Json;
using Veloce.Runner.Domain;
using Veloce.Runner.Providers.Aws;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Providers.Aws;

public class AwsProviderTests
{
    [Test]
    public async Task StatusDescribesEveryKindOfManagedResource()
    {
        using var aws = new AwsFixture();
        var lease = Ec2Lease.Begin(LeaseKind.Run, AwsFixture.Id, LeaseLifetime.Default, AwsFixture.Now);
        var tags = AwsFixture.Tags(lease);
        object managedOnly = new[] { new { Key = "veloce:managed", Value = "true" } };
        aws.Override = (start, _) => start.ArgumentList[1] switch
        {
            "describe-instances" => AwsFixture.Output(AwsFixture.DescribeInstances(AwsFixture.DescribedInstance(AwsFixture.Instance, "running", tags))),
            "list-schedules" => AwsFixture.Output($$"""{"Schedules":[{"Name":"{{lease.Name}}","State":"ENABLED"}]}"""),
            "describe-security-groups" => AwsFixture.Output(JsonSerializer.Serialize(new { SecurityGroups = new[]
                { new { GroupId = "sg-1", VpcId = "vpc-test", Tags = tags } } })),
            "describe-volumes" => AwsFixture.Output(JsonSerializer.Serialize(new { Volumes = new[]
                { new { VolumeId = "vol-1", State = "available", AvailabilityZone = "us-east-2a", Attachments = Array.Empty<object>(), Tags = managedOnly } } })),
            _ => null
        };

        var lines = (await aws.Provider.StatusAsync(default)).Select(resource => resource.Describe()).ToArray();

        const string deadline = "2026-12-06T15:15:30.0000000+00:00";
        string[] expected =
        [
            $"Instance {AwsFixture.Instance} veloce-run-1796570130-20261206-111530-abcdef01 running c7a.16xlarge us-east-2a {deadline}",
            $"Schedule veloce-run-1796570130-20261206-111530-abcdef01 ENABLED {deadline}",
            $"SecurityGroup sg-1 veloce-run-1796570130-20261206-111530-abcdef01 vpc-test {deadline}",
            "Volume vol-1 available us-east-2a unknown-deadline"
        ];
        await Assert.That(lines.SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task CleanupRejectsAMalformedInstanceIdBeforeAnyAwsCall()
    {
        using var aws = new AwsFixture();

        await Assert.That(async () => await aws.Provider.CleanupAsync(new RemoteCleanup.One("--help"), dryRun: false, default)).Throws<UsageException>();

        await Assert.That(aws.Calls.Count).IsEqualTo(0);
        await Assert.That(aws.HttpRequests).IsEqualTo(0);
    }

    [Test]
    public async Task SpecReportsTheMachineAndCalibrationOfItsCurrentInstance()
    {
        using var aws = new AwsFixture();
        var calibrated = (AwsSpec)aws.Provider.ParseTarget(new RemoteTargetOptions("c7a.16xlarge", null, null, null));
        var uncalibrated = (AwsSpec)aws.Provider.ParseTarget(new RemoteTargetOptions("hpc6a.48xlarge", null, null, null));

        var swapped = calibrated with { Instance = uncalibrated.Instance };

        await Assert.That(calibrated.CcrlBenchMilliseconds).IsEqualTo(1714);
        await Assert.That(swapped.MachineName).IsEqualTo("hpc6a.48xlarge");
        await Assert.That(swapped.CcrlBenchMilliseconds).IsNull();
    }

    [Test]
    public async Task ResolveRejectsATargetAnotherProviderParsed()
    {
        using var sandbox = new RunnerFixture();
        using var aws = new AwsFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);

        await Assert.That(() => aws.Provider.Resolve(new TestRemoteSpec(), repo, OpeningBooks.EightMoves.Book)).Throws<ArgumentException>();
    }
}
