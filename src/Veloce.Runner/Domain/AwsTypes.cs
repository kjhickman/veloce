using System.Net;
using System.Net.Sockets;

namespace Veloce.Runner.Domain;

internal sealed record Ec2InstanceType
{
    public const string DefaultName = "c7a.16xlarge";

    public static Ec2InstanceType Builder { get; } = new("t3.medium", 1, 0.0416m);
    private static readonly Ec2InstanceType C7a16XLarge = new("c7a.16xlarge", 64, 3.285m, loadedStockfish10BenchMilliseconds: 1714);
    private static readonly Ec2InstanceType Hpc6a48XLarge = new("hpc6a.48xlarge", 96, 2.880m);

    private Ec2InstanceType(string name, int physicalCores, decimal usdPerHour, int? loadedStockfish10BenchMilliseconds = null)
    {
        Name = name;
        PhysicalCores = physicalCores;
        UsdPerHour = usdPerHour;
        LoadedStockfish10BenchMilliseconds = loadedStockfish10BenchMilliseconds;
    }

    public string Name { get; }
    public int PhysicalCores { get; }
    public decimal UsdPerHour { get; }
    public int? LoadedStockfish10BenchMilliseconds { get; }

    public static Ec2InstanceType ForMatch(string? name) => (name ?? DefaultName) switch
    {
        "c7a.16xlarge" => C7a16XLarge,
        "hpc6a.48xlarge" => Hpc6a48XLarge,
        _ => throw new UsageException($"Unsupported EC2 match instance type '{name}'. Use one of: c7a.16xlarge, hpc6a.48xlarge.")
    };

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

    public static SshCidr Parse(string value) =>
        IPNetwork.TryParse(value, out var network) && network.BaseAddress.AddressFamily == AddressFamily.InterNetwork
            && network.PrefixLength > 0 && network.ToString() == value
            ? new SshCidr(value)
            : throw new UsageException($"Invalid SSH CIDR '{value}'. Use a canonical IPv4 network with prefix length 1 to 32 and no host bits set.");

    public override string ToString() => Value;
}
