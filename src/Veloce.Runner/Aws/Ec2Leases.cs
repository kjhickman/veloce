using System.Globalization;
using System.Text.Json;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;

namespace Veloce.Runner.Aws;

internal enum ResourceKind { Instance, Schedule, SecurityGroup, Volume }

internal sealed record ManagedResource(ResourceKind Kind, string Id, string Name, string State, string Detail, Ec2Lease? Lease);

internal abstract record CleanupScope
{
    private CleanupScope() { }

    public sealed record Expired : CleanupScope;
    public sealed record All : CleanupScope;
    public sealed record One(InstanceId Instance) : CleanupScope;
}

internal sealed class Ec2Leases(AwsCli aws, IChildProcesses processes, HttpClient http, TimeProvider timeProvider)
{
    public const string WatchdogRoleName = "veloce-runner-watchdog";
    internal const string RootDevice = "/dev/sda1";
    internal static readonly TimeSpan TeardownTimeout = TimeSpan.FromSeconds(60);

    private const string WatchdogPolicyName = "terminate-managed-instances";
    private const string ScheduleTarget = "arn:aws:scheduler:::aws-sdk:ec2:terminateInstances";
    private const string ManagedFilter = $"Name=tag:{Ec2Lease.ManagedTag},Values=true";
    private const string InstanceNotFound = "InvalidInstanceID.NotFound";
    private const string ScheduleNotFound = "ResourceNotFoundException";
    private static readonly TimeSpan BootTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(2);
    private static readonly Uri CallerAddressService = new("https://checkip.amazonaws.com");

    public async Task<T> WithInstanceAsync<T>(LeaseRequest request, Func<LeasedInstance, CancellationToken, Task<T>> body,
        Action<RunLine> onLine, CancellationToken ct)
    {
        if (request.Instance.BuilderOnly != (request.Kind == LeaseKind.Build))
            throw new UsageException($"EC2 instance type '{request.Instance.Name}' cannot be used for a {request.Kind} lease.");

        var account = ReadAccountAsync(ct);
        var caller = ProbeCallerAsync(request.SshCidr, ct);
        await Task.WhenAll(account, caller);

        var role = EnsureWatchdogRoleAsync(await account, ct);
        var placements = ResolvePlacementsAsync(request.Instance, ct);
        var expiry = ReadCredentialExpiryAsync(ct);
        var sweep = SweepAsync(new CleanupScope.Expired(), dryRun: false, timeProvider.GetUtcNow(), clockVerified: true, ct, onLine);
        await Task.WhenAll(role, placements, expiry, sweep);

        using var identity = await SshIdentity.CreateAsync(processes, ct);
        var now = timeProvider.GetUtcNow();
        var lease = Ec2Lease.Begin(request.Kind, request.Id, request.Lifetime, now);
        if (await expiry is { } until && until < lease.Deadline)
            onLine(new RunLine($"Warning: AWS credentials expire at {until:O}, before the lease deadline. The guest timer and EventBridge watchdog do not need caller credentials.", true));

        var launch = new LaunchProgress();
        Exception? failure = null;
        try
        {
            var choices = await placements;
            launch.Group = await CreateSecurityGroupAsync(lease, choices[0].VpcId, ct);
            await AuthorizeSshAsync(launch.Group, await caller, ct);
            var (id, zone) = await RunInstanceAsync(lease, request, choices, launch.Group, identity, now, launch, ct);
            await ArmWatchdogAsync(lease, id, await role, ct);
            launch.State = new LaunchState.Armed(id);
            onLine(new RunLine(string.Create(CultureInfo.InvariantCulture,
                $"Leased {id} ({request.Instance.Name}, {zone}). Watchdog deadline {lease.Deadline:O}. Estimated compute cost at that deadline: ${request.Instance.WorstCaseUsd(request.Lifetime):F2}."), false));

            var ssh = await WaitUntilGuestArmedAsync(lease, id, request.Instance, identity, ct);
            return await body(new LeasedInstance(lease, id, zone, ssh), ct);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            using var teardown = new CancellationTokenSource(TeardownTimeout, timeProvider);
            await ReleaseAsync(lease, launch, failure, onLine, teardown.Token);
            ct.ThrowIfCancellationRequested();
        }
    }

    public async Task<IReadOnlyList<ManagedResource>> StatusAsync(CancellationToken ct)
    {
        var instances = ListInstancesAsync(ct);
        var schedules = ListSchedulesAsync(ct);
        var groups = ListGroupsAsync(ct);
        var volumes = ListVolumesAsync(ct);
        await Task.WhenAll(instances, schedules, groups, volumes);
        return [.. await instances, .. await schedules, .. await groups, .. await volumes];
    }

    public async Task<IReadOnlyList<ManagedResource>> CleanupAsync(CleanupScope scope, bool dryRun, CancellationToken ct)
    {
        var clockVerified = false;
        if (scope is CleanupScope.Expired)
        {
            using var clock = await CheckClockAsync(ct);
            clockVerified = true;
        }
        else
        {
            try
            {
                using var clock = await CheckClockAsync(ct);
                clockVerified = true;
            }
            catch (RunnerException)
            {
            }
        }

        return await SweepAsync(scope, dryRun, timeProvider.GetUtcNow(), clockVerified, ct);
    }

    private async Task<IReadOnlyList<ManagedResource>> SweepAsync(CleanupScope scope, bool dryRun, DateTimeOffset now, bool clockVerified,
        CancellationToken ct, Action<RunLine>? onLine = null)
    {
        var resources = await StatusAsync(ct);
        var instances = resources.Where(resource => resource.Kind == ResourceKind.Instance).ToArray();
        var active = instances.Where(resource => resource.State != "shutting-down").ToArray();
        var selected = scope switch
        {
            CleanupScope.All => active,
            CleanupScope.One one => [instances.SingleOrDefault(resource => resource.Id == one.Instance.Value)
                ?? throw new RunnerException($"Instance {one.Instance} is not a live runner-owned instance.")],
            _ => active.Where(Expired).ToArray()
        };

        if (onLine is not null && active.Length > selected.Length)
            onLine(new RunLine($"Warning: {active.Length - selected.Length} other runner instance(s) may share this account's EC2 quota. Run 'just aws-status' to inspect.", true));

        var removed = new List<ManagedResource>();
        var terminatedLeases = new HashSet<Ec2Lease>();
        foreach (var instance in selected)
        {
            if (!dryRun && instance.State != "shutting-down")
            {
                await TerminateAndVerifyAsync(InstanceId.Parse(instance.Id), ct);
                if (onLine is not null)
                    onLine(new RunLine($"Warning: Expired instance {instance.Id} was still active. Terminated it during the sweep.", true));
            }

            if (instance.Lease is { } lease)
                terminatedLeases.Add(lease);
            removed.Add(instance);
        }

        foreach (var resource in resources.Where(resource => resource.Kind != ResourceKind.Instance))
        {
            var ownedByTerminated = resource.Lease is { } lease && terminatedLeases.Contains(lease);
            var eligible = ownedByTerminated || (clockVerified && scope is not CleanupScope.One && Expired(resource));
            if (!eligible)
                continue;
            if (resource.Kind == ResourceKind.Schedule && !ownedByTerminated && (resource.Lease is null
                || active.Any(instance => (instance.Lease ?? Ec2Lease.TryParseName(instance.Name)) == resource.Lease && !selected.Contains(instance))))
                continue;

            if (dryRun || await RemoveAsync(resource, ct))
                removed.Add(resource);
        }

        return removed;

        bool Expired(ManagedResource resource) => resource.Lease?.IsExpired(now) ?? true;
    }

    private async Task<string> ReadAccountAsync(CancellationToken ct)
    {
        var reply = await aws.CallAsync(ct, "sts", "get-caller-identity");
        if (reply is AwsReply.Ok ok && Text(ok.Body, "Account") is { Length: 12 } account && account.All(char.IsAsciiDigit))
            return account;

        throw new RunnerException($"Cannot verify AWS credentials. Sign in to AWS, for example with 'aws sso login'. {reply.Describe()}");
    }

    private async Task<SshCidr> ProbeCallerAsync(SshCidr? requested, CancellationToken ct)
    {
        using var response = await CheckClockAsync(ct);
        if (requested is not null)
            return requested;

        try
        {
            return SshCidr.Parse($"{(await response.Content.ReadAsStringAsync(ct)).Trim()}/32");
        }
        catch (UsageException ex)
        {
            throw new RunnerException("checkip.amazonaws.com did not return a canonical IPv4 address. Pass --ssh-cidr to set SSH ingress.", ex);
        }
    }

    private async Task<HttpResponseMessage> CheckClockAsync(CancellationToken ct)
    {
        try
        {
            var response = await http.GetAsync(CallerAddressService, ct);
            if (response.IsSuccessStatusCode && response.Headers.Date is { } serverTime
                && (serverTime - timeProvider.GetUtcNow()).Duration() <= MaxClockSkew)
                return response;

            using (response)
            {
                if (!response.IsSuccessStatusCode || response.Headers.Date is null)
                    throw new RunnerException("Cannot verify the local clock against checkip.amazonaws.com. No usable Date header was returned.");

                throw new RunnerException("The local clock differs from AWS by more than two minutes. Sync the clock before creating or cleaning up EC2 leases.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new RunnerException($"Cannot verify the local clock against checkip.amazonaws.com. {ex.Message}", ex);
        }
    }

    private async Task<DateTimeOffset?> ReadCredentialExpiryAsync(CancellationToken ct)
    {
        var reply = await aws.CallAsync(ct, "configure", "export-credentials");
        return reply is AwsReply.Ok ok && DateTimeOffset.TryParse(Text(ok.Body, "Expiration"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var expiry) ? expiry : null;
    }

    private async Task<WatchdogRole> EnsureWatchdogRoleAsync(string account, CancellationToken ct)
    {
        var arn = $"arn:aws:iam::{account}:role/{WatchdogRoleName}";
        var trust = JsonSerializer.Serialize(new
        {
            Version = "2012-10-17",
            Statement = new[] { new { Effect = "Allow", Principal = new { Service = "scheduler.amazonaws.com" }, Action = "sts:AssumeRole",
                Condition = new { StringEquals = new Dictionary<string, string> { ["aws:SourceAccount"] = account } } } }
        });
        var policy = JsonSerializer.Serialize(new
        {
            Version = "2012-10-17",
            Statement = new[] { new { Effect = "Allow", Action = "ec2:TerminateInstances", Resource = $"arn:aws:ec2:{AwsCli.Region}:{account}:instance/*",
                Condition = new { StringEquals = new Dictionary<string, string> { [$"ec2:ResourceTag/{Ec2Lease.ManagedTag}"] = "true" } } } }
        });

        var changed = false;
        var role = await aws.CallAsync(ct, "iam", "get-role", "--role-name", WatchdogRoleName);
        if (role is AwsReply.Rejected { Code: "NoSuchEntity" })
        {
            var created = await aws.CallAsync(ct, "iam", "create-role", "--role-name", WatchdogRoleName, "--assume-role-policy-document", trust);
            if (created is AwsReply.Rejected { Code: "EntityAlreadyExists" } or AwsReply.Unknown)
                role = await aws.CallAsync(ct, "iam", "get-role", "--role-name", WatchdogRoleName);
            else
                role = created;
            changed = true;
        }

        if (role is not AwsReply.Ok existing || !existing.Body.TryGetProperty("Role", out var value) || Text(value, "Arn") != arn)
            throw new RunnerException($"Cannot verify the EventBridge watchdog role '{WatchdogRoleName}'. {role.Describe()}");
        if (!MatchesPolicy(value, "AssumeRolePolicyDocument", trust))
        {
            await aws.RequireAsync("Updating the EventBridge watchdog trust", ct, "iam", "update-assume-role-policy", "--role-name", WatchdogRoleName,
                "--policy-document", trust);
            changed = true;
        }

        var inline = await aws.CallAsync(ct, "iam", "get-role-policy", "--role-name", WatchdogRoleName, "--policy-name", WatchdogPolicyName);
        if (inline is not (AwsReply.Ok or AwsReply.Rejected { Code: "NoSuchEntity" }))
            throw new RunnerException($"Cannot read the EventBridge watchdog policy. {inline.Describe()}");
        if (inline is not AwsReply.Ok current || !MatchesPolicy(current.Body, "PolicyDocument", policy))
        {
            await aws.RequireAsync("Writing the EventBridge watchdog policy", ct, "iam", "put-role-policy", "--role-name", WatchdogRoleName,
                "--policy-name", WatchdogPolicyName, "--policy-document", policy);
            changed = true;
        }

        return new WatchdogRole(arn, changed);
    }

    private static bool MatchesPolicy(JsonElement parent, string name, string expected)
    {
        if (!parent.TryGetProperty(name, out var document))
            return false;

        using var desired = JsonDocument.Parse(expected);
        if (document.ValueKind != JsonValueKind.String)
            return JsonElement.DeepEquals(document, desired.RootElement);

        try
        {
            using var decoded = JsonDocument.Parse(Uri.UnescapeDataString(document.GetString()!));
            return JsonElement.DeepEquals(decoded.RootElement, desired.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<Placement[]> ResolvePlacementsAsync(Ec2InstanceType type, CancellationToken ct)
    {
        var offerings = aws.RequireAsync("Looking up EC2 instance offerings", ct, "ec2", "describe-instance-type-offerings", "--location-type",
            "availability-zone", "--filters", $"Name=instance-type,Values={type.Name}");
        var subnets = aws.RequireAsync("Looking up EC2 default subnets", ct, "ec2", "describe-subnets", "--filters",
            "Name=default-for-az,Values=true", "Name=state,Values=available");
        await Task.WhenAll(offerings, subnets);

        var zones = Items(await offerings, "InstanceTypeOfferings").Select(item => RequiredText(item, "Location")).ToHashSet(StringComparer.Ordinal);
        var placements = Items(await subnets, "Subnets").Select(item => new Placement(RequiredText(item, "AvailabilityZone"),
            RequiredText(item, "SubnetId"), RequiredText(item, "VpcId"))).Where(item => zones.Contains(item.Zone))
            .OrderBy(item => item.Zone, StringComparer.Ordinal).ToArray();
        if (placements.Length == 0)
            throw new RunnerException($"No default subnet in {AwsCli.Region} offers {type.Name}. Check EC2 instance offerings and default subnets.");
        if (placements.Any(placement => placement.VpcId != placements[0].VpcId))
            throw new RunnerException("EC2 default subnets for the requested instance type must belong to the same VPC.");

        return placements;
    }

    private async Task<string> CreateSecurityGroupAsync(Ec2Lease lease, string vpc, CancellationToken ct)
    {
        var reply = await aws.CallAsync(ct, "ec2", "create-security-group", "--group-name", lease.Name, "--vpc-id", vpc,
            "--description", "SSH access for one Veloce runner lease", "--tag-specifications", TagSpecifications(lease, "security-group"));
        if (reply is AwsReply.Ok ok && Text(ok.Body, "GroupId") is { } id)
            return id;
        if (reply is AwsReply.Ok or AwsReply.Rejected { Code: "InvalidGroup.Duplicate" } or AwsReply.Unknown)
        {
            var groups = await aws.RequireAsync("Finding the EC2 lease security group", ct, "ec2", "describe-security-groups", "--filters",
                $"Name=group-name,Values={lease.Name}", $"Name=vpc-id,Values={vpc}", ManagedFilter);
            if (Items(groups, "SecurityGroups").SingleOrDefault(group => Ec2Lease.TryParseTags(ReadTags(group)) == lease) is { ValueKind: JsonValueKind.Object } group)
                return RequiredText(group, "GroupId");
        }

        throw new RunnerException($"Cannot create the EC2 lease security group. {reply.Describe()}");
    }

    private async Task AuthorizeSshAsync(string group, SshCidr cidr, CancellationToken ct)
    {
        var reply = await aws.CallAsync(ct, "ec2", "authorize-security-group-ingress", "--group-id", group, "--protocol", "tcp", "--port", "22", "--cidr", cidr.Value);
        if (reply is not (AwsReply.Ok or AwsReply.Rejected { Code: "InvalidPermission.Duplicate" }))
            throw new RunnerException($"Cannot authorize SSH ingress on {group}. {reply.Describe()}");
    }

    private async Task<(InstanceId Id, string Zone)> RunInstanceAsync(Ec2Lease lease, LeaseRequest request, Placement[] placements,
        string group, SshIdentity identity, DateTimeOffset now, LaunchProgress launch, CancellationToken ct)
    {
        var userData = CloudInit.Render(lease, identity, now);
        for (var attempt = 0; attempt < placements.Length; attempt++)
        {
            var placement = placements[attempt];
            var path = Path.Combine(identity.Directory, $"run-instances.{attempt}.json");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            using (var file = new FileStream(path, options))
            {
                await JsonSerializer.SerializeAsync(file, new
                {
                    ImageId = request.Image.Value, InstanceType = request.Instance.Name, MinCount = 1, MaxCount = 1,
                    ClientToken = lease.ClientToken(attempt), InstanceInitiatedShutdownBehavior = "terminate", UserData = userData,
                    MetadataOptions = new { HttpTokens = "required" },
                    NetworkInterfaces = new[] { new { DeviceIndex = 0, SubnetId = placement.SubnetId, Groups = new[] { group },
                        AssociatePublicIpAddress = true, DeleteOnTermination = true } },
                    BlockDeviceMappings = new[] { new { DeviceName = RootDevice, Ebs = new { DeleteOnTermination = true, VolumeType = "gp3" } } },
                    TagSpecifications = Tags(lease, "instance", "volume")
                }, cancellationToken: ct);
            }

            ct.ThrowIfCancellationRequested();
            launch.State = new LaunchState.Ambiguous(path);
            var reply = await RequestInstanceAsync(path, ct);
            if (reply is AwsReply.Rejected rejected)
            {
                launch.State = new LaunchState.NotRequested();
                if (rejected.Code is "InsufficientInstanceCapacity" or "Unsupported")
                    continue;
                if (rejected.Code == "VcpuLimitExceeded")
                    throw new RunnerException($"EC2 vCPU quota cannot fit {request.Instance.Name}. Run 'just aws-status' to inspect active leases. {rejected.Message}");
                if (rejected.Code.StartsWith("InvalidAMIID.", StringComparison.Ordinal))
                    throw new RunnerException($"EC2 could not launch AMI {request.Image}. Run 'just aws-build-image' or pass --ami. {rejected.Message}");
                throw new RunnerException($"EC2 rejected {request.Instance.Name} in {placement.Zone}. {reply.Describe()}");
            }

            for (var retry = 0; retry < 2 && ReadLaunchedId(reply) is null; retry++)
                reply = await RequestInstanceAsync(path, ct);

            var id = ReadLaunchedId(reply) ?? throw new RunnerException($"EC2 did not confirm launch of '{lease.Name}'. {reply.Describe()}");
            launch.State = new LaunchState.Created(id);
            return (id, placement.Zone);
        }

        throw new RunnerException($"No EC2 capacity for {request.Instance.Name} in the available subnets in {AwsCli.Region}.");
    }

    private Task<AwsReply> RequestInstanceAsync(string path, CancellationToken ct) =>
        aws.CallAsync(ct, "ec2", "run-instances", "--cli-input-json", $"file://{path}");

    private static InstanceId? ReadLaunchedId(AwsReply reply) => reply is AwsReply.Ok ok
        && Items(ok.Body, "Instances").ToArray() is [var instance]
        && Text(instance, "InstanceId") is { } id && DomainSyntax.IsEc2Id(id, "i-") ? InstanceId.Parse(id) : null;

    private async Task ArmWatchdogAsync(Ec2Lease lease, InstanceId id, WatchdogRole role, CancellationToken ct)
    {
        var input = JsonSerializer.Serialize(new { InstanceIds = new[] { id.Value } });
        var target = JsonSerializer.Serialize(new { Arn = ScheduleTarget, RoleArn = role.Arn, Input = input,
            RetryPolicy = new { MaximumEventAgeInSeconds = 86400, MaximumRetryAttempts = 185 } });
        var propagationRetries = 0;
        var unknownRetries = 0;
        while (true)
        {
            var reply = await aws.CallAsync(ct, "scheduler", "create-schedule", "--name", lease.Name, "--client-token", lease.Name,
                "--schedule-expression", lease.WatchdogExpression, "--schedule-expression-timezone", "UTC", "--flexible-time-window", "Mode=OFF",
                "--action-after-completion", "DELETE", "--target", target);
            if (reply is AwsReply.Ok)
                return;
            if (reply is AwsReply.Rejected { Code: "ValidationException" } && role.Changed && propagationRetries < 4)
            {
                await DelayAsync(2 << propagationRetries++, ct);
                continue;
            }

            if (reply is AwsReply.Unknown or AwsReply.Rejected { Code: "ConflictException" })
            {
                var schedule = await aws.CallAsync(ct, "scheduler", "get-schedule", "--name", lease.Name);
                if (schedule is AwsReply.Ok found && Text(found.Body, "State") == "ENABLED"
                    && Text(found.Body, "ScheduleExpression") == lease.WatchdogExpression && Text(found.Body, "ScheduleExpressionTimezone") == "UTC"
                    && Text(found.Body, "ActionAfterCompletion") == "DELETE" && Text(Child(found.Body, "FlexibleTimeWindow"), "Mode") == "OFF"
                    && Child(found.Body, "Target") is var actual && Text(actual, "Arn") == ScheduleTarget
                    && Text(actual, "RoleArn") == role.Arn && MatchesPolicy(actual, "Input", input))
                    return;
                if (reply is AwsReply.Unknown && schedule is not AwsReply.Ok && unknownRetries++ < 2)
                    continue;
            }

            throw new RunnerException($"Could not arm the EventBridge watchdog for {id}. The runner will attempt immediate termination. {reply.Describe()}");
        }
    }

    private async Task<SshEndpoint> WaitUntilGuestArmedAsync(Ec2Lease lease, InstanceId id, Ec2InstanceType instance, SshIdentity identity, CancellationToken ct)
    {
        var available = lease.AttachDeadline - timeProvider.GetUtcNow();
        if (available <= TimeSpan.Zero)
            throw new RunnerException($"The attach deadline elapsed before {id} was ready.");

        using var timeout = new CancellationTokenSource(available < BootTimeout ? available : BootTimeout, timeProvider);
        using var boot = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var token = boot.Token;
        var command = "export LC_ALL=C; cloud-init status --wait; status=$?; { [ $status -eq 0 ] || [ $status -eq 2 ]; } && systemctl is-active --quiet veloce-deadline.timer";
        if (lease.Kind == LeaseKind.Run)
            command += string.Create(CultureInfo.InvariantCulture, $""" && [ "$(ulimit -n)" -ge 65536 ] && [ "$(nproc)" -eq {instance.PhysicalCores} ] && lscpu | grep -qE '^Thread\(s\) per core:[[:space:]]+1$'""");

        try
        {
            SshEndpoint? ssh = null;
            while (ssh is null)
            {
                var described = await DescribeInstanceAsync(id, token);
                if (described is AwsReply.Ok ok && Instance(ok.Body) is { ValueKind: JsonValueKind.Object } found)
                {
                    var state = State(found);
                    if (state is "shutting-down" or "terminated" or "stopping" or "stopped")
                        throw new RunnerException($"Instance {id} entered {state} before it was ready. {Text(Child(found, "StateReason"), "Message")}".TrimEnd());
                    if (state == "running" && Text(found, "PublicIpAddress") is { } address)
                        ssh = identity.At(address);
                }
                else if (described is AwsReply.Rejected { Code: not InstanceNotFound })
                {
                    throw new RunnerException($"Cannot find the public IPv4 address for {id}. {described.Describe()}");
                }

                if (ssh is null)
                    await DelayAsync(2, token);
            }

            for (var delay = 1; ; delay = Math.Min(delay * 2, 8))
            {
                var result = await processes.CaptureAsync(ssh.Run(command), token);
                token.ThrowIfCancellationRequested();
                if (MatchValidation.Succeeded(result.Exit))
                    return ssh;
                if (result.Exit.Code != 255)
                    throw new RunnerException($"Instance {id} did not verify its guest deadline timer or match prerequisites. {result.StandardOutput.Trim()} {result.StandardError.Trim()}".TrimEnd());

                await DelayAsync(delay, token);
            }
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new RunnerException($"Timed out waiting for the guest deadline timer on {id}.", ex);
        }
    }

    private async Task ReleaseAsync(Ec2Lease lease, LaunchProgress launch, Exception? failure, Action<RunLine> onLine, CancellationToken ct)
    {
        InstanceId? id = null;
        try
        {
            id = launch.State switch
            {
                LaunchState.Created created => created.Id,
                LaunchState.Armed armed => armed.Id,
                LaunchState.Ambiguous ambiguous => await ReconcileLaunchAsync(lease, ambiguous.RequestFile, ct),
                _ => null
            };
            if (id is not null)
                await TerminateAndVerifyAsync(id, ct);
        }
        catch (Exception ex) when (ex is RunnerException or OperationCanceledException)
        {
            var subject = id is null ? $"instance for '{lease.Name}'" : $"instance {id}";
            var fallback = launch.State is LaunchState.Armed
                ? $"The EventBridge watchdog remains scheduled for {lease.Deadline:O}."
                : "The EventBridge watchdog could not be confirmed. Check AWS immediately.";
            var command = id is null ? "just aws-status" : $"just aws-cleanup --instance {id}";
            throw new RunnerException($"Could not confirm termination of {subject}. {fallback} Run '{command}'. {ex.Message} {failure?.Message}".TrimEnd(), failure ?? ex);
        }

        if (id is not null)
        {
            onLine(new RunLine($"Terminated {id}.", false));
            await TryRemoveAsync(new ManagedResource(ResourceKind.Schedule, lease.Name, lease.Name, "", "", lease));
        }

        if (launch.Group is { } group)
            await TryRemoveAsync(new ManagedResource(ResourceKind.SecurityGroup, group, lease.Name, "", "", lease));

        async Task TryRemoveAsync(ManagedResource resource)
        {
            try
            {
                await RemoveAsync(resource, ct);
            }
            catch (Exception ex) when (ex is RunnerException or OperationCanceledException)
            {
                onLine(new RunLine($"Warning: Could not remove {resource.Kind} '{resource.Id}'. {ex.Message}", true));
            }
        }
    }

    private async Task<InstanceId> ReconcileLaunchAsync(Ec2Lease lease, string path, CancellationToken ct)
    {
        var reply = await RequestInstanceAsync(path, ct);
        if (ReadLaunchedId(reply) is { } id)
            return id;

        var owned = (await ListInstancesAsync(ct)).Where(instance => instance.Lease == lease).ToArray();
        if (owned.Length == 1)
            return InstanceId.Parse(owned[0].Id);

        throw new RunnerException($"The EC2 launch outcome is still unknown after replaying the original request. {reply.Describe()}");
    }

    private async Task TerminateAndVerifyAsync(InstanceId id, CancellationToken ct)
    {
        var until = timeProvider.GetUtcNow().AddSeconds(15);
        AwsReply reply;
        do
        {
            reply = await aws.CallAsync(ct, "ec2", "terminate-instances", "--instance-ids", id.Value);
            if (reply is AwsReply.Ok)
                break;
            if (reply is AwsReply.Rejected { Code: not InstanceNotFound })
                throw new RunnerException($"EC2 rejected termination of {id}. {reply.Describe()}");

            if (await DescribeInstanceAsync(id, ct) is AwsReply.Ok read && State(Instance(read.Body)) is "shutting-down" or "terminated")
                return;
            await DelayAsync(2, ct);
        } while (timeProvider.GetUtcNow() < until);

        until = timeProvider.GetUtcNow().AddSeconds(10);
        do
        {
            var described = await DescribeInstanceAsync(id, ct);
            if (described is AwsReply.Ok ok && State(Instance(ok.Body)) is "shutting-down" or "terminated")
                return;
            await DelayAsync(2, ct);
        } while (timeProvider.GetUtcNow() < until);

        throw new RunnerException($"EC2 did not confirm {id} is shutting down or terminated. {reply.Describe()}");
    }

    private async Task<bool> RemoveAsync(ManagedResource resource, CancellationToken ct)
    {
        var reply = resource.Kind switch
        {
            ResourceKind.Schedule => await aws.CallAsync(ct, "scheduler", "delete-schedule", "--name", resource.Id),
            ResourceKind.SecurityGroup => await aws.CallAsync(ct, "ec2", "delete-security-group", "--group-id", resource.Id),
            ResourceKind.Volume => await aws.CallAsync(ct, "ec2", "delete-volume", "--volume-id", resource.Id),
            _ => throw new InvalidOperationException("Use verified termination for instances.")
        };

        return reply switch
        {
            AwsReply.Ok or AwsReply.Rejected { Code: ScheduleNotFound or "InvalidGroup.NotFound" or "InvalidVolume.NotFound" } => true,
            AwsReply.Rejected { Code: "DependencyViolation" or "VolumeInUse" } => false,
            _ => throw new RunnerException($"Could not remove '{resource.Id}'. {reply.Describe()}")
        };
    }

    private Task<AwsReply> DescribeInstanceAsync(InstanceId id, CancellationToken ct) =>
        aws.CallAsync(ct, "ec2", "describe-instances", "--instance-ids", id.Value);

    private async Task<ManagedResource[]> ListInstancesAsync(CancellationToken ct)
    {
        var response = await aws.RequireAsync("Listing managed EC2 instances", ct, "ec2", "describe-instances", "--filters", ManagedFilter,
            "Name=instance-state-name,Values=pending,running,stopping,stopped,shutting-down");
        return Instances(response).Select(item => Resource(ResourceKind.Instance, item, "InstanceId", State(item),
            $"{Text(item, "InstanceType")} {Text(Child(item, "Placement"), "AvailabilityZone")}".Trim())).OfType<ManagedResource>().ToArray();
    }

    private async Task<ManagedResource[]> ListSchedulesAsync(CancellationToken ct)
    {
        var response = await aws.RequireAsync("Listing EventBridge watchdogs", ct, "scheduler", "list-schedules", "--name-prefix", Ec2Lease.NamePrefix,
            "--group-name", "default");
        return Items(response, "Schedules").Where(item => Text(item, "GroupName") is null or "default").Select(item =>
        {
            var name = RequiredText(item, "Name");
            return new ManagedResource(ResourceKind.Schedule, name, name, Text(item, "State") ?? "", "", Ec2Lease.TryParseName(name));
        }).ToArray();
    }

    private async Task<ManagedResource[]> ListGroupsAsync(CancellationToken ct)
    {
        var response = await aws.RequireAsync("Listing managed EC2 security groups", ct, "ec2", "describe-security-groups", "--filters", ManagedFilter);
        return Items(response, "SecurityGroups").Select(item => Resource(ResourceKind.SecurityGroup, item, "GroupId", "",
            Text(item, "VpcId") ?? "")).OfType<ManagedResource>().ToArray();
    }

    private async Task<ManagedResource[]> ListVolumesAsync(CancellationToken ct)
    {
        var response = await aws.RequireAsync("Listing managed unattached EBS volumes", ct, "ec2", "describe-volumes", "--filters", ManagedFilter,
            "Name=status,Values=available");
        return Items(response, "Volumes").Where(item => Text(item, "State") == "available" && !Items(item, "Attachments").Any())
            .Select(item => Resource(ResourceKind.Volume, item, "VolumeId", "available", Text(item, "AvailabilityZone") ?? ""))
            .OfType<ManagedResource>().ToArray();
    }

    private static ManagedResource? Resource(ResourceKind kind, JsonElement item, string id, string state, string detail)
    {
        var tags = ReadTags(item);
        return tags.GetValueOrDefault(Ec2Lease.ManagedTag) == "true"
            ? new ManagedResource(kind, RequiredText(item, id), tags.GetValueOrDefault("Name") ?? "", state, detail, Ec2Lease.TryParseTags(tags))
            : null;
    }

    private static Dictionary<string, string> ReadTags(JsonElement item) => Items(item, "Tags")
        .ToDictionary(tag => RequiredText(tag, "Key"), tag => RequiredText(tag, "Value"), StringComparer.Ordinal);

    private static object[] Tags(Ec2Lease lease, params string[] kinds) => kinds.Select(kind => new
    {
        ResourceType = kind, Tags = lease.Tags.OrderBy(tag => tag.Key, StringComparer.Ordinal).Select(tag => new { tag.Key, tag.Value })
    }).ToArray();

    private static string TagSpecifications(Ec2Lease lease, params string[] kinds) => JsonSerializer.Serialize(Tags(lease, kinds));

    private static JsonElement Instance(JsonElement body) => Instances(body).SingleOrDefault();
    private static IEnumerable<JsonElement> Instances(JsonElement body) => Items(body, "Reservations").SelectMany(item => Items(item, "Instances"));
    private static string State(JsonElement instance) => Text(Child(instance, "State"), "Name") ?? "";
    private static JsonElement Child(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var child) ? child : default;
    private static IEnumerable<JsonElement> Items(JsonElement item, string name) => Child(item, name) is { ValueKind: JsonValueKind.Array } child ? child.EnumerateArray() : [];
    private static string? Text(JsonElement item, string name) => Child(item, name) is { ValueKind: JsonValueKind.String } child ? child.GetString() : null;
    private static string RequiredText(JsonElement item, string name) => Text(item, name) ?? throw new RunnerException($"AWS CLI response is missing '{name}'.");
    private Task DelayAsync(int seconds, CancellationToken ct) => Task.Delay(TimeSpan.FromSeconds(seconds), timeProvider, ct);

    private sealed record WatchdogRole(string Arn, bool Changed);
    private sealed record Placement(string Zone, string SubnetId, string VpcId);

    private abstract record LaunchState
    {
        private LaunchState() { }

        public sealed record NotRequested : LaunchState;
        public sealed record Ambiguous(string RequestFile) : LaunchState;
        public sealed record Created(InstanceId Id) : LaunchState;
        public sealed record Armed(InstanceId Id) : LaunchState;
    }

    private sealed class LaunchProgress
    {
        public LaunchState State { get; set; } = new LaunchState.NotRequested();
        public string? Group { get; set; }
    }
}
