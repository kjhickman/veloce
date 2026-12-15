using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Veloce.Runner.Domain;
using Veloce.Runner.Remote;

namespace Veloce.Runner.Providers.Aws;

internal enum LeaseKind { Run, Build }

internal sealed record Ec2Lease
{
    public const string ManagedTag = "veloce:managed";
    public const string RunIdTag = "veloce:run-id";
    public const string DeadlineTag = "veloce:deadline";
    public const string NamePrefix = "veloce-";

    public static readonly TimeSpan StageWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan AttachMargin = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan ExpiryGrace = TimeSpan.FromMinutes(5);

    private Ec2Lease(LeaseKind kind, RunId id, DateTimeOffset deadline)
    {
        Kind = kind;
        Id = id;
        Deadline = deadline;
    }

    public LeaseKind Kind { get; }
    public RunId Id { get; }
    public DateTimeOffset Deadline { get; }

    public static Ec2Lease Begin(LeaseKind kind, RunId id, LeaseLifetime lifetime, DateTimeOffset now) =>
        new(kind, id, DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() + lifetime.Seconds));

    public string Name => $"{NamePrefix}{(Kind == LeaseKind.Run ? "run" : "build")}-{DeadlineTagValue}-{Id}";

    public ImmutableDictionary<string, string> Tags => ImmutableDictionary<string, string>.Empty
        .Add("Name", Name).Add(ManagedTag, "true").Add(RunIdTag, Id.Value).Add(DeadlineTag, DeadlineTagValue);

    public string ClientToken(int placementAttempt) => string.Create(CultureInfo.InvariantCulture, $"{Name}-{placementAttempt}");

    public string WatchdogExpression => string.Create(CultureInfo.InvariantCulture, $"at({Deadline.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss})");

    public string OnCalendarExpression => string.Create(CultureInfo.InvariantCulture, $"{Deadline.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC");

    public DateTimeOffset AttachDeadline => Deadline - AttachMargin;

    public bool IsExpired(DateTimeOffset now) => now >= Deadline + ExpiryGrace;

    private string DeadlineTagValue => Deadline.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    public static Ec2Lease? TryParseName(string name)
    {
        if (!name.StartsWith(NamePrefix, StringComparison.Ordinal)
            || name[NamePrefix.Length..].Split('-', 3) is not [var kindName, var deadline, var id]
            || !long.TryParse(deadline, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds > DateTimeOffset.MaxValue.Add(-ExpiryGrace).ToUnixTimeSeconds())
            return null;

        var kind = kindName switch { "run" => LeaseKind.Run, "build" => LeaseKind.Build, _ => (LeaseKind?)null };
        if (kind is null)
            return null;

        try
        {
            var lease = new Ec2Lease(kind.Value, RunId.Parse(id), DateTimeOffset.FromUnixTimeSeconds(seconds));
            return lease.Name == name ? lease : null;
        }
        catch (UsageException)
        {
            return null;
        }
    }

    public static Ec2Lease? TryParseTags(IReadOnlyDictionary<string, string> tags) =>
        tags.TryGetValue("Name", out var name) && TryParseName(name) is { } lease
            && lease.Tags.All(tag => tags.TryGetValue(tag.Key, out var value) && value == tag.Value) ? lease : null;
}

internal sealed record LeaseRequest(LeaseKind Kind, RunId Id, Ec2InstanceType Instance, AmiId Image, LeaseLifetime Lifetime, SshCidr? SshCidr);

internal sealed record LeasedInstance(Ec2Lease Lease, InstanceId Id, string Zone, SshEndpoint Ssh);

internal static class CloudInit
{
    public static string Render(Ec2Lease lease, SshIdentity identity, DateTimeOffset now)
    {
        List<string[]> commands =
        [
            ["systemctl", "daemon-reload"],
            ["systemctl", "enable", "--now", "veloce-deadline.timer"]
        ];
        if (lease.Kind == LeaseKind.Run && now + Ec2Lease.StageWindow < lease.Deadline)
            commands.Add(["systemd-run", $"--unit={RemoteLayout.StageWatchdogUnit}",
                $"--on-active={Ec2Lease.StageWindow.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s", "/usr/sbin/shutdown", "-P", "now"]);

        return "#cloud-config\n" + JsonSerializer.Serialize(new
        {
            ssh_deletekeys = true,
            ssh_keys = new { ed25519_private = identity.HostPrivateKey, ed25519_public = identity.HostPublicKey },
            ssh_authorized_keys = new[] { identity.ClientPublicKey },
            write_files = new[]
            {
                new { path = "/etc/systemd/system/veloce-deadline.service", permissions = "0644",
                    content = "[Service]\nType=oneshot\nExecStart=/usr/sbin/shutdown -P now\n" },
                new { path = "/etc/systemd/system/veloce-deadline.timer", permissions = "0644",
                    content = $"[Timer]\nOnCalendar={lease.OnCalendarExpression}\nAccuracySec=1s\nPersistent=true\n\n[Install]\nWantedBy=timers.target\n" }
            },
            runcmd = commands
        }) + "\n";
    }
}
