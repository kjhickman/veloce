using Veloce.Runner.Domain;
using Veloce.Runner.Providers.Aws;

namespace Veloce.Runner.UnitTests.Providers.Aws;

public class AwsTypesTests
{
    [Test]
    [Arguments("c7a.16xlarge", 64)]
    [Arguments("hpc6a.48xlarge", 96)]
    public async Task MatchCapacityUsesPhysicalCores(string name, int cores)
    {
        var instance = Ec2InstanceType.ForMatch(name);
        await Assert.That(instance.Name).IsEqualTo(name);
        await Assert.That(instance.PhysicalCores).IsEqualTo(cores);
    }

    [Test]
    public async Task DefaultAndBuilderAreSeparateRegistryEntries()
    {
        await Assert.That(Ec2InstanceType.ForMatch(null).Name).IsEqualTo(Ec2InstanceType.DefaultName);
        await Assert.That(Ec2InstanceType.Builder.Name).IsEqualTo("t3.medium");
        await Assert.That(() => Ec2InstanceType.ForMatch("t3.medium")).Throws<UsageException>();
        await Assert.That(() => Ec2InstanceType.ForMatch("c7a.32xlarge")).Throws<UsageException>();
    }

    [Test]
    public async Task LeaseLifetimeDefaultsToFourHoursForMatchesThirtyMinutesForSpeedAndCapsAtTwelve()
    {
        await Assert.That(LeaseLifetime.Default.Seconds).IsEqualTo(14_400);
        await Assert.That(LeaseLifetime.SpeedDefault.Seconds).IsEqualTo(1_800);
        await Assert.That(Ec2InstanceType.ForMatch(null).WorstCaseUsd(LeaseLifetime.SpeedDefault)).IsEqualTo(1.64m);
        await Assert.That(LeaseLifetime.FromSeconds(300).Seconds).IsEqualTo(300);
        await Assert.That(LeaseLifetime.FromSeconds(43_200).Seconds).IsEqualTo(43_200);
        await Assert.That(() => LeaseLifetime.FromSeconds(299)).Throws<UsageException>();
        await Assert.That(() => LeaseLifetime.FromSeconds(43_201)).Throws<UsageException>();
    }

    [Test]
    public async Task Ec2IdsRequireTheCorrectPrefixAndLowercaseHex()
    {
        await Assert.That(AmiId.Parse("ami-0123456789abcdef0").Value).IsEqualTo("ami-0123456789abcdef0");
        await Assert.That(InstanceId.Parse("i-0123abcd").Value).IsEqualTo("i-0123abcd");
        await Assert.That(() => AmiId.Parse("ami-0123ABCd")).Throws<UsageException>();
        await Assert.That(() => AmiId.Parse("i-0123abcd")).Throws<UsageException>();
        await Assert.That(() => InstanceId.Parse("i-0123abcde")).Throws<UsageException>();
        await Assert.That(() => InstanceId.Parse("--help")).Throws<UsageException>();
    }
}
