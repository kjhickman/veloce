using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Veloce.Runner.Domain;

internal abstract record RemoteSpec
{
    public abstract string MachineName { get; }
    public abstract int? CcrlBenchMilliseconds { get; }
    public abstract int LeaseSeconds { get; }
    public abstract decimal WorstCaseUsd { get; }
}

internal enum RemoteWorkload { Match, Speed, Spsa }

internal sealed record RemoteTargetOptions(string? Machine, string? Image, int? MaxSeconds, SshCidr? SshCidr,
    RemoteWorkload Workload = RemoteWorkload.Match);

internal sealed record RemoteResource(string Kind, string Id, string Name, string State, string Detail, DateTimeOffset? Deadline)
{
    public string Describe() => string.Join(' ', new[]
    {
        Kind, Id, Name == Id ? "" : Name, State, Detail, Deadline?.ToString("O", CultureInfo.InvariantCulture) ?? "unknown-deadline"
    }.Where(value => value.Length > 0));
}

internal abstract record RemoteCleanup
{
    private RemoteCleanup() { }

    public sealed record Expired : RemoteCleanup;
    public sealed record All : RemoteCleanup;
    public sealed record One(string Instance) : RemoteCleanup;
}

internal sealed record SshCidr
{
    private SshCidr(string value) => Value = value;

    public string Value { get; }

    public static SshCidr Parse(string value) =>
        IPNetwork.TryParse(value, out var network) && network.BaseAddress.AddressFamily == AddressFamily.InterNetwork
            && network.PrefixLength > 0 && network.ToString() == value
            ? new SshCidr(value)
            : throw new UsageException($"Invalid SSH CIDR '{value}'. Use a canonical IPv4 network with prefix length 1 to 32 and no host bits set.");

    public override string ToString() => Value;
}
