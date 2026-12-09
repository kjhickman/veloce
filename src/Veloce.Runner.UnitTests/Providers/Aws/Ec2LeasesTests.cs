using System.Text.Json;
using Veloce.Runner.Domain;
using Veloce.Runner.Providers.Aws;

namespace Veloce.Runner.UnitTests.Providers.Aws;

public class Ec2LeasesTests
{
    [Test]
    [Arguments("c7a.16xlarge", 64, "us-east-2a", "subnet-a")]
    [Arguments("hpc6a.48xlarge", 96, "us-east-2b", "subnet-b")]
    public async Task JobRunsOnlyAfterBothShutdownTimersAreArmed(string type, int cores, string zone, string subnet)
    {
        using var aws = new AwsFixture();
        var request = AwsFixture.Request(type);
        var result = await aws.Leases.WithInstanceAsync(request, async (guest, _) =>
        {
            await Assert.That(guest.Id.Value).IsEqualTo(AwsFixture.Instance);
            await Assert.That(guest.Zone).IsEqualTo(zone);
            await Assert.That(aws.Index("create-schedule") < aws.Index("ssh")).IsTrue();
            await Assert.That(aws.Index("terminate-instances")).IsEqualTo(-1);
            var ssh = aws.Calls[aws.Index("ssh")];
            await Assert.That(ssh.ArgumentList[^1]).Contains("cloud-init status --wait").And.Contains("[ $status -eq 2 ]")
                .And.Contains("systemctl is-active --quiet veloce-deadline.timer").And.Contains("$(ulimit -n)\" -ge 65536")
                .And.Contains($"$(nproc)\" -eq {cores}").And.Contains("Thread\\(s\\) per core:");
            await Assert.That(ssh.ArgumentList.Contains("StrictHostKeyChecking=yes")).IsTrue();
            var knownHosts = ssh.ArgumentList.Single(arg => arg.StartsWith("UserKnownHostsFile=", StringComparison.Ordinal)).Split('=', 2)[1].Trim('"');
            await Assert.That(await File.ReadAllTextAsync(knownHosts)).IsEqualTo($"veloce-runner-host {AwsFixture.HostPublic}\n");
            return guest.Lease;
        }, aws.Lines.Add, default);

        var launch = aws.Launches.Single();
        using var requestJson = JsonDocument.Parse(launch.Json);
        var root = requestJson.RootElement;
        await Assert.That(root.GetProperty("ImageId").GetString()).IsEqualTo(AwsFixture.Image);
        await Assert.That(root.GetProperty("InstanceType").GetString()).IsEqualTo(type);
        await Assert.That(root.GetProperty("MinCount").GetInt32()).IsEqualTo(1);
        await Assert.That(root.GetProperty("MaxCount").GetInt32()).IsEqualTo(1);
        await Assert.That(root.TryGetProperty("InstanceMarketOptions", out _)).IsFalse();
        await Assert.That(root.GetProperty("InstanceInitiatedShutdownBehavior").GetString()).IsEqualTo("terminate");
        await Assert.That(root.GetProperty("MetadataOptions").GetProperty("HttpTokens").GetString()).IsEqualTo("required");
        var network = root.GetProperty("NetworkInterfaces")[0];
        await Assert.That(network.GetProperty("SubnetId").GetString()).IsEqualTo(subnet);
        await Assert.That(network.GetProperty("Groups")[0].GetString()).IsEqualTo(AwsFixture.Group);
        await Assert.That(network.GetProperty("AssociatePublicIpAddress").GetBoolean() && network.GetProperty("DeleteOnTermination").GetBoolean()).IsTrue();
        await Assert.That(root.GetProperty("BlockDeviceMappings")[0].GetProperty("Ebs").GetProperty("DeleteOnTermination").GetBoolean()).IsTrue();
        var tags = root.GetProperty("TagSpecifications").EnumerateArray().ToDictionary(item => item.GetProperty("ResourceType").GetString()!);
        foreach (var kind in new[] { "instance", "volume" })
        {
            var values = tags[kind].GetProperty("Tags").EnumerateArray().ToDictionary(tag => tag.GetProperty("Key").GetString()!, tag => tag.GetProperty("Value").GetString()!);
            await Assert.That(Ec2Lease.TryParseTags(values)).IsEqualTo(result);
        }
        var config = root.GetProperty("UserData").GetString()!;
        await Assert.That(config.StartsWith("#cloud-config\n", StringComparison.Ordinal)).IsTrue();
        await Assert.That(config).Contains(result.OnCalendarExpression);
        await Assert.That(File.Exists(launch.Path)).IsFalse();
        await Assert.That(AwsFixture.Arg(aws.Calls[aws.Index("authorize-security-group-ingress")], "--cidr")).IsEqualTo("203.0.113.8/32");

        var schedule = aws.Calls[aws.Index("create-schedule")];
        await Assert.That(AwsFixture.Arg(schedule, "--name")).IsEqualTo(result.Name);
        await Assert.That(AwsFixture.Arg(schedule, "--schedule-expression")).IsEqualTo(result.WatchdogExpression);
        await Assert.That(AwsFixture.Arg(schedule, "--action-after-completion")).IsEqualTo("DELETE");
        await Assert.That(AwsFixture.Arg(schedule, "--flexible-time-window")).IsEqualTo("Mode=OFF");
        using var target = JsonDocument.Parse(AwsFixture.Arg(schedule, "--target"));
        await Assert.That(target.RootElement.GetProperty("Arn").GetString()).IsEqualTo("arn:aws:scheduler:::aws-sdk:ec2:terminateInstances");
        await Assert.That(target.RootElement.GetProperty("RoleArn").GetString()).IsEqualTo(AwsFixture.Role);
        using var input = JsonDocument.Parse(target.RootElement.GetProperty("Input").GetString()!);
        await Assert.That(input.RootElement.GetProperty("InstanceIds")[0].GetString()).IsEqualTo(AwsFixture.Instance);
        var release = aws.Index("terminate-instances");
        await Assert.That(aws.Index("delete-schedule") > release).IsTrue();
        await Assert.That(aws.Index("update-assume-role-policy") < aws.Index("run-instances")).IsTrue();
        await Assert.That(aws.Index("put-role-policy") < aws.Index("run-instances")).IsTrue();
    }

    [Test]
    public async Task CreatesMissingWatchdogRoleAndConvergesPolicyBeforeLaunching()
    {
        using var aws = new AwsFixture();
        aws.Override = (start, _) => start.ArgumentList.ElementAtOrDefault(1) switch
        {
            "get-role" => AwsFixture.Rejected("NoSuchEntity"),
            "create-role" => AwsFixture.Output($$$"""{"Role":{"Arn":"{{{AwsFixture.Role}}}"}}"""),
            _ => null
        };

        await aws.Leases.WithInstanceAsync(AwsFixture.Request(), (_, _) => Task.FromResult(0), aws.Lines.Add, default);

        await Assert.That(aws.Index("create-role") >= 0 && aws.Index("create-role") < aws.Index("run-instances")).IsTrue();
        foreach (var (operation, expected) in new[] { ("update-assume-role-policy", AwsFixture.Trust), ("put-role-policy", AwsFixture.Policy) })
        {
            var index = aws.Index(operation);
            await Assert.That(index >= 0 && index < aws.Index("run-instances")).IsTrue();
            using var actualJson = JsonDocument.Parse(AwsFixture.Arg(aws.Calls[index], "--policy-document"));
            using var expectedJson = JsonDocument.Parse(expected);
            await Assert.That(JsonElement.DeepEquals(actualJson.RootElement, expectedJson.RootElement)).IsTrue();
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AmbiguousScheduleRetriesIdempotentlyAndFailsClosedOtherwise(bool retrySucceeds)
    {
        using var aws = new AwsFixture();
        var attempts = 0;
        aws.Override = (start, _) =>
        {
            if (start.FileName != "aws" || start.ArgumentList[1] != "create-schedule")
                return null;

            attempts++;
            return retrySucceeds && attempts == 2 ? AwsFixture.Output() : AwsFixture.Output(code: 255, error: "response lost");
        };

        var run = () => aws.Leases.WithInstanceAsync(AwsFixture.Request(), (_, _) => Task.FromResult(7), aws.Lines.Add, default);
        if (retrySucceeds)
            await Assert.That(await run()).IsEqualTo(7);
        else
            await Assert.That(async () => await run()).Throws<RunnerException>().WithMessageContaining("Could not arm the EventBridge watchdog");

        await Assert.That(attempts).IsEqualTo(retrySucceeds ? 2 : 3);
        await Assert.That(aws.Index("terminate-instances") > aws.Index("create-schedule")).IsTrue();
        await Assert.That(aws.Index("ssh") >= 0).IsEqualTo(retrySucceeds);
    }

    [Test]
    [Arguments("scheduler")]
    [Arguments("guest")]
    public async Task AnUnarmedWatchdogPreventsTheBodyAndTerminatesTheInstance(string failure)
    {
        using var aws = new AwsFixture();
        aws.Override = (start, _) => (start.FileName, start.ArgumentList.ElementAtOrDefault(1), failure) switch
        {
            ("aws", "create-schedule", "scheduler") => AwsFixture.Rejected("AccessDeniedException"),
            ("ssh", _, "guest") => AwsFixture.Output("cloud-init status: done", code: 1),
            _ => null
        };
        var bodyRan = false;
        var run = () => aws.Leases.WithInstanceAsync(AwsFixture.Request(), (_, _) => Task.FromResult(bodyRan = true), aws.Lines.Add, default);

        await Assert.That(async () => await run()).Throws<RunnerException>()
            .WithMessageContaining(failure == "scheduler" ? "Could not arm the EventBridge watchdog" : "did not verify its guest deadline timer");
        await Assert.That(bodyRan).IsFalse();
        await Assert.That(aws.Index("terminate-instances") > aws.Index("create-schedule")).IsTrue();
        await Assert.That(aws.Index("delete-schedule") > aws.Index("terminate-instances")).IsTrue();
    }

    [Test]
    public async Task TeardownThatCannotBeConfirmedBlocksSuccessAndLeavesTheWatchdog()
    {
        using var aws = new AwsFixture();
        aws.Override = (start, _) => start.FileName == "aws" && start.ArgumentList[1] == "terminate-instances"
            ? AwsFixture.Rejected("UnauthorizedOperation") : null;

        await Assert.That(async () => await aws.Leases.WithInstanceAsync(AwsFixture.Request(), (_, _) => Task.FromResult(3), aws.Lines.Add, default))
            .Throws<RunnerException>().WithMessageContaining("The EventBridge watchdog remains scheduled");
        await Assert.That(aws.Index("delete-schedule")).IsEqualTo(-1);
    }

    [Test]
    [Arguments("launch")]
    [Arguments("watchdog")]
    [Arguments("guest")]
    [Arguments("body")]
    public async Task CallerCancellationStillReconcilesAndTerminatesOnAFreshToken(string phase)
    {
        using var aws = new AwsFixture();
        using var caller = new CancellationTokenSource();
        var fresh = false;
        CancellationToken replay = default;
        aws.Override = (start, token) =>
        {
            string command = start.FileName == "aws" ? start.ArgumentList[1] : start.FileName;
            if (command == "run-instances" && aws.Launches.Count == 2)
                replay = token;
            if (command == "terminate-instances")
                fresh = token != caller.Token && !token.IsCancellationRequested;
            if (phase switch
                {
                    "launch" => command == "run-instances" && aws.Launches.Count == 1,
                    "watchdog" => command == "create-schedule",
                    "guest" => command == "ssh",
                    _ => false
                })
                caller.Cancel();
            return null;
        };

        await Assert.That(async () => await aws.Leases.WithInstanceAsync(AwsFixture.Request(), (_, _) =>
        {
            caller.Cancel();
            return Task.FromResult(0);
        }, aws.Lines.Add, caller.Token)).Throws<OperationCanceledException>();

        await Assert.That(fresh).IsTrue();
        await Assert.That(aws.Index("delete-schedule") > aws.Index("terminate-instances")).IsTrue();
        if (phase == "launch")
        {
            await Assert.That(replay != caller.Token && !replay.IsCancellationRequested).IsTrue();
            await Assert.That(aws.Launches.Select(launch => (launch.Path, launch.Json)).Distinct().Count()).IsEqualTo(1);
            await Assert.That(aws.Launches.Count).IsEqualTo(2);
            await Assert.That(aws.Index("create-schedule")).IsEqualTo(-1);
        }
    }

    [Test]
    [Arguments("capacity", "subnet-b", false)]
    [Arguments("unknown", "subnet-a", true)]
    [Arguments("server-error", "subnet-a", true)]
    public async Task OnlyDefiniteCapacityRejectionUsesADifferentPlacement(string outcome, string lastSubnet, bool sameRequest)
    {
        using var aws = new AwsFixture();
        aws.Override = (start, _) => start.FileName != "aws" || start.ArgumentList[1] != "run-instances" || aws.Launches.Count != 1 ? null
            : outcome switch
            {
                "capacity" => AwsFixture.Rejected("InsufficientInstanceCapacity"),
                "server-error" => AwsFixture.Rejected("InternalError"),
                _ => AwsFixture.Output(code: 255, error: "lost response")
            };

        await aws.Leases.WithInstanceAsync(AwsFixture.Request("c7a.16xlarge"), (_, _) => Task.FromResult(0), aws.Lines.Add, default);

        await Assert.That(aws.Launches.Count).IsEqualTo(2);
        await Assert.That(aws.Launches[0].Json == aws.Launches[1].Json).IsEqualTo(sameRequest);
        using var first = JsonDocument.Parse(aws.Launches[0].Json);
        using var last = JsonDocument.Parse(aws.Launches[1].Json);
        await Assert.That(last.RootElement.GetProperty("NetworkInterfaces")[0].GetProperty("SubnetId").GetString()).IsEqualTo(lastSubnet);
        await Assert.That(first.RootElement.GetProperty("ClientToken").GetString() == last.RootElement.GetProperty("ClientToken").GetString()).IsEqualTo(sameRequest);
    }

    [Test]
    public async Task LaunchSweepsExpiredInstancesBeforeRequestingANewInstance()
    {
        using var aws = new AwsFixture();
        const string expiredId = "i-0123456789abcdef1";
        var expired = Ec2Lease.Begin(LeaseKind.Run, RunId.Parse("20261206-111531-abcdef01"), LeaseLifetime.Default, AwsFixture.Now.AddDays(-1));
        aws.Override = (start, _) => start.FileName == "aws" && start.ArgumentList[1] == "describe-instances" && start.ArgumentList.Contains("--filters")
            ? AwsFixture.Output(AwsFixture.DescribeInstances(AwsFixture.DescribedInstance(expiredId, "running", AwsFixture.Tags(expired))))
            : null;

        await aws.Leases.WithInstanceAsync(AwsFixture.Request(), (_, _) => Task.FromResult(0), aws.Lines.Add, default);

        await Assert.That(AwsFixture.Arg(aws.Calls[aws.Index("terminate-instances")], "--instance-ids")).IsEqualTo(expiredId);
        await Assert.That(aws.Index("terminate-instances") < aws.Index("run-instances")).IsTrue();
        await Assert.That(aws.Lines.Any(line => line.IsError && line.Text.Contains(expiredId, StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task LeasesFromThePreRenameRunnerSurviveTheSweep()
    {
        using var aws = new AwsFixture();
        const string liveId = "i-0123456789abcdef1";
        const string name = "veloce-run-1796559330-20261206-111000-abcdef02";
        object tags = new[]
        {
            new { Key = "Name", Value = name }, new { Key = "veloce:managed", Value = "true" },
            new { Key = "veloce:run-id", Value = "20261206-111000-abcdef02" }, new { Key = "veloce:deadline", Value = "1796559330" }
        };
        aws.Override = (start, _) => start.FileName != "aws" ? null : start.ArgumentList[1] switch
        {
            "describe-instances" when start.ArgumentList.Contains("--filters") => AwsFixture.Output(AwsFixture.DescribeInstances(
                AwsFixture.DescribedInstance(liveId, "running", tags))),
            "list-schedules" => AwsFixture.Output($$"""{"Schedules":[{"Name":"{{name}}"}]}"""),
            "describe-security-groups" => AwsFixture.Output(JsonSerializer.Serialize(new { SecurityGroups = new[] { new { GroupId = "sg-live", Tags = tags } } })),
            _ => null
        };

        var removed = await aws.Provider.CleanupAsync(new RemoteCleanup.Expired(), dryRun: false, default);
        await aws.Leases.WithInstanceAsync(AwsFixture.Request(), (_, _) => Task.FromResult(0), aws.Lines.Add, default);

        await Assert.That(removed.Count).IsEqualTo(0);
        await Assert.That(aws.Index("terminate-instances") > aws.Index("run-instances")).IsTrue();
        await Assert.That(aws.Calls.Any(call => call.ArgumentList.Contains(liveId) || call.ArgumentList.Contains(name) || call.ArgumentList.Contains("sg-live"))).IsFalse();
        await Assert.That(aws.Lines.Any(line => line.Text.Contains("1 other runner instance(s)", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    [Arguments(0, true)]
    [Arguments(121, false)]
    [Arguments(-121, false)]
    public async Task ExplicitSshCidrStillRequiresAlignedClocks(int skew, bool permitted)
    {
        using var aws = new AwsFixture { CheckIpBody = "not an IP", CheckIpDate = AwsFixture.Now.AddSeconds(skew) };
        var cidr = SshCidr.Parse("192.0.2.0/24");
        var request = AwsFixture.Request(cidr: cidr);
        if (permitted)
        {
            await aws.Leases.WithInstanceAsync(request, (_, _) => Task.FromResult(0), aws.Lines.Add, default);
            await Assert.That(AwsFixture.Arg(aws.Calls[aws.Index("authorize-security-group-ingress")], "--cidr")).IsEqualTo(cidr.Value);
        }
        else
        {
            await Assert.That(async () => await aws.Leases.WithInstanceAsync(request, (_, _) => Task.FromResult(0), aws.Lines.Add, default))
                .Throws<RunnerException>().WithMessageContaining("differs from AWS");
            await Assert.That(aws.Index("create-security-group")).IsEqualTo(-1);
        }

        await Assert.That(aws.HttpRequests).IsEqualTo(1);
    }

    [Test]
    [Arguments("expired", false)]
    [Arguments("expired", true)]
    [Arguments("all", false)]
    [Arguments("one", false)]
    public async Task CleanupScopeNeverRemovesFutureSchedulesOrAttachedVolumes(string scope, bool dryRun)
    {
        using var aws = new AwsFixture();
        var lifetime = LeaseLifetime.FromSeconds(300);
        var expired = Ec2Lease.Begin(LeaseKind.Run, AwsFixture.Id, lifetime, AwsFixture.Now.AddMinutes(-10));
        var live = Ec2Lease.Begin(LeaseKind.Run, RunId.Parse("20261206-111531-abcdef01"), lifetime, AwsFixture.Now.AddMinutes(-1));
        const string liveId = "i-0123456789abcdef1";
        var expiredTags = AwsFixture.Tags(expired);
        var liveTags = AwsFixture.Tags(live);
        aws.Override = (start, _) => start.ArgumentList[1] switch
        {
            "describe-instances" when start.ArgumentList.Contains("--filters") => AwsFixture.Output(AwsFixture.DescribeInstances(
                AwsFixture.DescribedInstance(AwsFixture.Instance, "running", expiredTags), AwsFixture.DescribedInstance(liveId, "running", liveTags),
                AwsFixture.DescribedInstance("i-0123456789abcdef2", "running"))),
            "list-schedules" => AwsFixture.Output($$"""{"Schedules":[{"Name":"{{expired.Name}}"},{"Name":"{{live.Name}}"},{"Name":"veloce-unrecognized"}]}"""),
            "describe-security-groups" => AwsFixture.Output(JsonSerializer.Serialize(new { SecurityGroups = new[]
                { new { GroupId = "sg-expired", Tags = expiredTags }, new { GroupId = "sg-live", Tags = liveTags } } })),
            "describe-volumes" => AwsFixture.Output(JsonSerializer.Serialize(new { Volumes = new object[]
                { new { VolumeId = "vol-expired", State = "available", Attachments = Array.Empty<object>(), Tags = expiredTags },
                  new { VolumeId = "vol-live", State = "available", Attachments = Array.Empty<object>(), Tags = liveTags },
                  new { VolumeId = "vol-attached", State = "in-use", Attachments = new[] { new { InstanceId = liveId } }, Tags = expiredTags } } })),
            _ => null
        };
        RemoteCleanup selection = scope switch
        {
            "one" => new RemoteCleanup.One(liveId),
            "all" => new RemoteCleanup.All(),
            _ => new RemoteCleanup.Expired()
        };

        var removed = (await aws.Provider.CleanupAsync(selection, dryRun, default)).Select(resource => resource.Id).ToHashSet(StringComparer.Ordinal);

        string[] expected = scope switch
        {
            "one" => [liveId, live.Name, "sg-live", "vol-live"],
            "all" => [AwsFixture.Instance, liveId, expired.Name, live.Name, "sg-expired", "sg-live", "vol-expired", "vol-live"],
            _ => [AwsFixture.Instance, expired.Name, "sg-expired", "vol-expired"]
        };
        await Assert.That(removed.SetEquals(expected)).IsTrue();
        var writes = aws.Calls.Where(command => command.ArgumentList[1] is "terminate-instances" or "delete-schedule" or "delete-security-group" or "delete-volume").ToArray();
        await Assert.That(writes.Length).IsEqualTo(dryRun ? 0 : expected.Length);
        await Assert.That(writes.Any(command => command.ArgumentList.Contains("vol-attached"))).IsFalse();
        if (scope == "expired")
            await Assert.That(writes.Any(command => command.ArgumentList.Contains(live.Name))).IsFalse();
    }

    [Test]
    [Arguments("all")]
    [Arguments("one")]
    public async Task EmergencyCleanupStillTerminatesWhenClockServiceFails(string scope)
    {
        using var aws = new AwsFixture { CheckIpDate = null };
        var live = Ec2Lease.Begin(LeaseKind.Run, RunId.Parse("20261206-111531-abcdef01"), LeaseLifetime.FromSeconds(300), AwsFixture.Now.AddMinutes(-1));
        const string liveId = "i-0123456789abcdef1";
        var liveTags = AwsFixture.Tags(live);
        aws.Override = (start, _) => start.ArgumentList[1] switch
        {
            "describe-instances" when start.ArgumentList.Contains("--filters") => AwsFixture.Output(AwsFixture.DescribeInstances(
                AwsFixture.DescribedInstance(liveId, "running", liveTags))),
            "list-schedules" => AwsFixture.Output($$"""{"Schedules":[{"Name":"{{live.Name}}"}]}"""),
            _ => null
        };
        RemoteCleanup selection = scope == "all" ? new RemoteCleanup.All() : new RemoteCleanup.One(liveId);

        var removed = (await aws.Provider.CleanupAsync(selection, dryRun: false, default)).Select(resource => resource.Id).ToHashSet(StringComparer.Ordinal);

        await Assert.That(removed.SetEquals([liveId, live.Name])).IsTrue();
    }
}
