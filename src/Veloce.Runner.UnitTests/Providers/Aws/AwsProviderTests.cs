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
        await Assert.That(() => aws.Provider.ResolveMachine(new TestRemoteSpec(), repo)).Throws<ArgumentException>();
    }

    [Test]
    public async Task SpeedWorkloadDefaultsToThirtyMinuteLeaseAndDollarSixtyFourWorstCase()
    {
        using var aws = new AwsFixture();
        var speed = (AwsSpec)aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, null, null, RemoteWorkload.Speed));
        var custom = (AwsSpec)aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, 600, null, RemoteWorkload.Speed));
        var match = (AwsSpec)aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, null, null, RemoteWorkload.Match));

        await Assert.That(speed.LeaseSeconds).IsEqualTo(1_800);
        await Assert.That(speed.WorstCaseUsd).IsEqualTo(1.64m);
        await Assert.That(custom.LeaseSeconds).IsEqualTo(600);
        await Assert.That(match.LeaseSeconds).IsEqualTo(14_400);
        await Assert.That(match.WorstCaseUsd).IsEqualTo(13.14m);
    }

    [Test]
    public async Task SpsaWorkloadDefaultsToAFiveHourLease()
    {
        using var aws = new AwsFixture();
        var spsa = (AwsSpec)aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, null, null, RemoteWorkload.Spsa));
        var custom = (AwsSpec)aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, 3_600, null, RemoteWorkload.Spsa));

        await Assert.That(spsa.LeaseSeconds).IsEqualTo(18_000);
        await Assert.That(spsa.WorstCaseUsd).IsEqualTo(16.43m);
        await Assert.That(custom.LeaseSeconds).IsEqualTo(3_600);
    }

    [Test]
    public async Task ResolveMachineChecksThePinnedImageForABookOnlyWhenAskedTo()
    {
        using var sandbox = new RunnerFixture();
        using var aws = new AwsFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        RunnerFixture.Write(sandbox.Root, "artifacts/runner/images/aws/us-east-2.json",
            $$"""{"image":"{{AwsFixture.Image}}","sourceHash":"any","books":["{{OpeningBooks.EightMoves.Book.Token}}"]}""");
        var spec = aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, null, null, RemoteWorkload.Spsa));

        await Assert.That(aws.Provider.ResolveMachine(spec, repo).Profile.RuntimeKey).IsEqualTo(AwsFixture.Image);
        await Assert.That(aws.Provider.ResolveMachine(spec, repo, OpeningBooks.EightMoves.Book).Profile.RuntimeKey).IsEqualTo(AwsFixture.Image);
        await Assert.That(() => aws.Provider.ResolveMachine(spec, repo, OpeningBooks.UhoLichess.Book)).Throws<UsageException>()
            .WithMessageContaining("does not contain opening book UHO_Lichess_4852_v1.epd. Run 'just remote build-image'.");
        await Assert.That(aws.Calls.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ResolveMachineFailsBeforeAnyAwsCallWithoutAPinnedImage()
    {
        using var sandbox = new RunnerFixture();
        using var aws = new AwsFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        var spec = aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, null, null, RemoteWorkload.Speed));

        await Assert.That(() => aws.Provider.ResolveMachine(spec, repo)).Throws<UsageException>();
        await Assert.That(aws.Calls.Count).IsEqualTo(0);
        await Assert.That(aws.HttpRequests).IsEqualTo(0);
    }

    [Test]
    public async Task ResolveMachineLeasesARunInstanceFromThePinnedImage()
    {
        using var sandbox = new RunnerFixture();
        using var aws = new AwsFixture();
        var repo = new Repository(sandbox.Root, sandbox.Root);
        RunnerFixture.Write(sandbox.Root, "artifacts/runner/images/aws/us-east-2.json",
            $$"""{"image":"{{AwsFixture.Image}}","sourceHash":"stale-hash","books":[]}""");
        var spec = aws.Provider.ParseTarget(new RemoteTargetOptions(null, null, null, null, RemoteWorkload.Speed));
        var lease = aws.Provider.ResolveMachine(spec, repo);
        await Assert.That(lease.Profile.EngineRid).IsEqualTo("linux-x64");
        await Assert.That(lease.Profile.Cores).IsEqualTo(64);
        await Assert.That(lease.Profile.TargetKey).IsEqualTo("aws:us-east-2:c7a.16xlarge");
        await Assert.That(aws.Calls.Count).IsEqualTo(0);

        var observed = await lease.WithMachineAsync(AwsFixture.Id, (machine, _) => Task.FromResult(machine), aws.Lines.Add, default);

        await Assert.That(observed.MachineType).IsEqualTo("c7a.16xlarge");
        await Assert.That(observed.Instance).IsEqualTo($"{AwsFixture.Instance} (us-east-2a)");
        await Assert.That(observed.AttachDeadline).IsEqualTo(AwsFixture.Now.AddSeconds(1_800) - Ec2Lease.AttachMargin);
        using var launch = JsonDocument.Parse(aws.Launches.Single().Json);
        await Assert.That(launch.RootElement.GetProperty("ImageId").GetString()).IsEqualTo(AwsFixture.Image);
        await Assert.That(aws.Launches.Single().Json).Contains("veloce-run-");
        await Assert.That(aws.Index("terminate-instances")).IsGreaterThan(aws.Index("run-instances"));
        await Assert.That(aws.Lines.Any(line => line.Text.Contains("different runner inputs", StringComparison.Ordinal))).IsFalse();
    }
}
