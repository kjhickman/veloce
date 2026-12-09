using System.Text.Json;
using Veloce.Runner.Domain;
using Veloce.Runner.Providers.Aws;
using Veloce.Runner.Remote;

namespace Veloce.Runner.UnitTests.Providers.Aws;

public class Ec2LeaseTests
{
    [Test]
    [Arguments("run")]
    [Arguments("build")]
    public async Task OwnershipAndBothTimersUseOneUtcDeadline(string kind)
    {
        var now = new DateTimeOffset(2026, 12, 6, 6, 15, 30, 500, TimeSpan.FromHours(-5));
        var lease = Ec2Lease.Begin(kind == "run" ? LeaseKind.Run : LeaseKind.Build, RunId.Parse("20261206-111530-abcdef01"), LeaseLifetime.Default, now);
        var deadline = new DateTimeOffset(2026, 12, 6, 15, 15, 30, TimeSpan.Zero);

        await Assert.That(lease.Name).IsEqualTo($"veloce-{kind}-{deadline.ToUnixTimeSeconds()}-20261206-111530-abcdef01");
        await Assert.That(lease.WatchdogExpression).IsEqualTo("at(2026-12-06T15:15:30)");
        await Assert.That(lease.OnCalendarExpression).IsEqualTo("2026-12-06 15:15:30 UTC");
        await Assert.That(Ec2Lease.TryParseName(lease.Name)).IsEqualTo(lease);
        await Assert.That(Ec2Lease.TryParseTags(lease.Tags)).IsEqualTo(lease);
        await Assert.That(Ec2Lease.TryParseTags(lease.Tags.SetItem(Ec2Lease.DeadlineTag, "1"))).IsNull();
        await Assert.That(Ec2Lease.TryParseTags(lease.Tags.SetItem(Ec2Lease.RunIdTag, "20261206-111530-abcdef02"))).IsNull();
        await Assert.That(Ec2Lease.TryParseTags(lease.Tags.Remove(Ec2Lease.ManagedTag))).IsNull();
        await Assert.That(lease.ClientToken(0)).IsNotEqualTo(lease.ClientToken(1));
        await Assert.That(lease.ClientToken(1).Length <= 64).IsTrue();
        await Assert.That(lease.IsExpired(deadline.AddMinutes(5).AddSeconds(-1))).IsFalse();
        await Assert.That(lease.IsExpired(deadline.AddMinutes(5))).IsTrue();
        await Assert.That(lease.AttachDeadline + RemoteJobClient.RecoveryTimeout + Ec2Leases.TeardownTimeout < deadline).IsTrue();
    }

    [Test]
    [Arguments("veloce-run-01796394922-20261204-143022-a1b2c3d4")]
    [Arguments("veloce-run-1796394922-20261204-143022-a1b2c3d4-extra")]
    [Arguments("veloce-run-9223372036854775807-20261204-143022-a1b2c3d4")]
    [Arguments("veloce-ami-1796394922-20261204-143022-a1b2c3d4")]
    [Arguments("other-run-1796394922-20261204-143022-a1b2c3d4")]
    public async Task RejectsNonCanonicalOwnershipNames(string name) => await Assert.That(Ec2Lease.TryParseName(name)).IsNull();

    [Test]
    [Arguments(false, 300, false)]
    [Arguments(false, 600, false)]
    [Arguments(false, 601, true)]
    [Arguments(true, 2700, false)]
    public async Task CloudInitSeparatesTheAbsoluteDeadlineFromTheOptionalStageTimer(bool builder, int seconds, bool stage)
    {
        using var aws = new AwsFixture();
        using var identity = await SshIdentity.CreateAsync(aws.Processes, default);
        var lease = Ec2Lease.Begin(builder ? LeaseKind.Build : LeaseKind.Run, AwsFixture.Id, LeaseLifetime.FromSeconds(seconds), AwsFixture.Now);
        var config = CloudInit.Render(lease, identity, AwsFixture.Now);
        await Assert.That(config.StartsWith("#cloud-config\n", StringComparison.Ordinal)).IsTrue();
        using var document = JsonDocument.Parse(config["#cloud-config\n".Length..]);
        var root = document.RootElement;
        await Assert.That(root.GetProperty("ssh_deletekeys").GetBoolean()).IsTrue();
        await Assert.That(root.GetProperty("ssh_keys").GetProperty("ed25519_private").GetString()).IsEqualTo(AwsFixture.HostPrivate);
        await Assert.That(root.GetProperty("ssh_keys").GetProperty("ed25519_public").GetString()).IsEqualTo(AwsFixture.HostPublic);
        await Assert.That(root.GetProperty("ssh_authorized_keys")[0].GetString()).IsEqualTo(AwsFixture.ClientPublic);
        var units = root.GetProperty("write_files").EnumerateArray().ToDictionary(file => file.GetProperty("path").GetString()!, file => file.GetProperty("content").GetString());
        await Assert.That(units["/etc/systemd/system/veloce-deadline.service"]).Contains("ExecStart=/usr/sbin/shutdown -P now\n");
        var timer = units["/etc/systemd/system/veloce-deadline.timer"];
        await Assert.That(timer).Contains($"OnCalendar={lease.OnCalendarExpression}\nAccuracySec=1s\nPersistent=true\n");
        var commands = root.GetProperty("runcmd").EnumerateArray().Select(command => string.Join(' ', command.EnumerateArray().Select(arg => arg.GetString()))).ToArray();
        string[] expected = stage
            ? ["systemctl daemon-reload", "systemctl enable --now veloce-deadline.timer", "systemd-run --unit=veloce-stage-watchdog --on-active=600s /usr/sbin/shutdown -P now"]
            : ["systemctl daemon-reload", "systemctl enable --now veloce-deadline.timer"];
        await Assert.That(commands.SequenceEqual(expected)).IsTrue();
    }
}
