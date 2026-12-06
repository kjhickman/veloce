using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Veloce.Runner.Domain;

internal sealed record Ec2InstanceType
{
    public const string DefaultName = "c7a.16xlarge";

    private static readonly FrozenDictionary<string, Ec2InstanceType> Known = new Ec2InstanceType[]
    {
        new("t3.medium", 1, 0.0416m, builderOnly: true),
        new("c7a.16xlarge", 64, 3.285m, builderOnly: false),
        new("hpc6a.48xlarge", 96, 2.880m, builderOnly: false)
    }.ToFrozenDictionary(type => type.Name, StringComparer.Ordinal);

    private Ec2InstanceType(string name, int physicalCores, decimal usdPerHour, bool builderOnly)
    {
        Name = name;
        PhysicalCores = physicalCores;
        UsdPerHour = usdPerHour;
        BuilderOnly = builderOnly;
    }

    public static Ec2InstanceType Builder { get; } = Known.Values.Single(type => type.BuilderOnly);

    public string Name { get; }
    public int PhysicalCores { get; }
    public decimal UsdPerHour { get; }
    public bool BuilderOnly { get; }

    public static Ec2InstanceType ForMatch(string? name) => Known.GetValueOrDefault(name ?? DefaultName) is { BuilderOnly: false } type
        ? type
        : throw new UsageException($"Unsupported EC2 match instance type '{name}'. Use one of: {string.Join(", ", Known.Values
            .Where(row => !row.BuilderOnly).Select(row => row.Name).Order(StringComparer.Ordinal))}.");

    public decimal WorstCaseUsd(LeaseLifetime lifetime) =>
        decimal.Round(UsdPerHour * lifetime.Seconds / 3600m, 2, MidpointRounding.AwayFromZero);
}

internal sealed record LeaseLifetime
{
    public const int DefaultSeconds = 14_400;
    public const int MinSeconds = 300;
    public const int MaxSeconds = 43_200;

    private LeaseLifetime(int seconds) => Seconds = seconds;

    public static LeaseLifetime Default { get; } = new(DefaultSeconds);

    public int Seconds { get; }

    public static LeaseLifetime FromSeconds(int seconds) => seconds is < MinSeconds or > MaxSeconds
        ? throw new UsageException($"The EC2 lifetime must be between {MinSeconds} and {MaxSeconds} seconds.")
        : new LeaseLifetime(seconds);
}

internal sealed record AmiId
{
    private AmiId(string value) => Value = value;

    public string Value { get; }

    public static AmiId Parse(string value) => DomainSyntax.IsEc2Id(value, "ami-")
        ? new AmiId(value)
        : throw new UsageException($"Invalid AMI ID '{value}'. Use ami- followed by 8 or 17 lowercase hex digits.");

    public override string ToString() => Value;
}

internal sealed record InstanceId
{
    private InstanceId(string value) => Value = value;

    public string Value { get; }

    public static InstanceId Parse(string value) => DomainSyntax.IsEc2Id(value, "i-")
        ? new InstanceId(value)
        : throw new UsageException($"Invalid EC2 instance ID '{value}'. Use i- followed by 8 or 17 lowercase hex digits.");

    public override string ToString() => Value;
}

internal sealed record SshCidr
{
    private SshCidr(string value) => Value = value;

    public string Value { get; }

    public static SshCidr Parse(string value)
    {
        var parts = value.Split('/');
        if (parts is [var host, var mask] && IPAddress.TryParse(host, out var address)
            && address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == host
            && int.TryParse(mask, NumberStyles.None, CultureInfo.InvariantCulture, out var prefix)
            && prefix is >= 1 and <= 32 && mask == prefix.ToString(CultureInfo.InvariantCulture)
            && (prefix == 32 || (BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes()) & (uint.MaxValue >> prefix)) == 0))
            return new SshCidr(value);

        throw new UsageException($"Invalid SSH CIDR '{value}'. Use a canonical IPv4 network with prefix length 1 to 32 and no host bits set.");
    }

    public override string ToString() => Value;
}
