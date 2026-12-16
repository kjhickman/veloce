using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Veloce.Evaluation.Nnue;

namespace Veloce.UnitTests;

public class NetworkTests
{
    private const int HiddenSize = Network.HiddenSize;
    private const int FeatureBiasIndex = Network.InputCount * HiddenSize;
    private const int OutputWeightsIndex = FeatureBiasIndex + HiddenSize;
    private const int OutputBiasIndex = OutputWeightsIndex + 16 * HiddenSize;
    private const int BulletFileLength = 15_763_520;

    [Test]
    public async Task Load_WithBulletQuantisedLayout_ReadsEachSection()
    {
        var values = new short[BulletFileLength / sizeof(short)];
        var random = new Random(20_261_207);
        for (var i = 0; i < OutputBiasIndex + 8; i++)
        {
            values[i] = i is >= OutputWeightsIndex and < OutputBiasIndex
                ? (short)random.Next(-Network.MaxOutputWeight, Network.MaxOutputWeight + 1)
                : (short)random.Next(short.MinValue, short.MaxValue + 1);
        }

        var network = TestNetworks.Load(values);

        var featureWeightsMatch = MemoryMarshal.Cast<HiddenLayer, short>(network.FeatureWeights)
            .SequenceEqual(values.AsSpan(0, FeatureBiasIndex));
        var featureBiasMatches = ((ReadOnlySpan<short>)network.FeatureBias)
            .SequenceEqual(values.AsSpan(FeatureBiasIndex, HiddenSize));

        var mismatchedBuckets = new List<int>();
        for (var bucketIndex = 0; bucketIndex < 8; bucketIndex++)
        {
            var start = OutputWeightsIndex + bucketIndex * 2 * HiddenSize;
            var bucket = network.GetOutputBucket(2 + 4 * bucketIndex);
            if (!((ReadOnlySpan<short>)bucket.UsWeights).SequenceEqual(values.AsSpan(start, HiddenSize))
                || !((ReadOnlySpan<short>)bucket.ThemWeights).SequenceEqual(values.AsSpan(start + HiddenSize, HiddenSize))
                || bucket.Bias != values[OutputBiasIndex + bucketIndex])
            {
                mismatchedBuckets.Add(bucketIndex);
            }
        }

        await Assert.That(featureWeightsMatch).IsTrue();
        await Assert.That(featureBiasMatches).IsTrue();
        await Assert.That(mismatchedBuckets).IsEmpty();
    }

    [Test]
    [Arguments(0)]
    [Arguments(BulletFileLength - 1)]
    [Arguments(BulletFileLength + 1)]
    [Arguments(15_763_472)]
    [Arguments(7_881_792)]
    [Arguments(3_940_928)]
    [Arguments(1_581_632)]
    [Arguments(394_816)]
    [Arguments(401_984)]
    public async Task Load_WhenLengthIsNotBulletQuantisedLength_ThrowsInvalidData(int length)
    {
        var stream = new MemoryStream(new byte[length]);

        await Assert.That(() => Network.Load(stream)).Throws<InvalidDataException>();
    }

    [Test]
    [Arguments(0, (short)(Network.MaxOutputWeight + 1))]
    [Arguments(16 * HiddenSize - 1, (short)-(Network.MaxOutputWeight + 1))]
    [Arguments(16 * HiddenSize - 1, short.MinValue)]
    public async Task Load_WhenAnOutputWeightIsBeyondTheBound_ThrowsNamingTheBound(int offset, short weight)
    {
        var values = new short[BulletFileLength / sizeof(short)];
        values[OutputWeightsIndex + offset] = weight;

        var exception = await Assert.That(() => TestNetworks.Load(values)).Throws<InvalidDataException>();

        await Assert.That(exception!.Message).Contains($"±{Network.MaxOutputWeight}");
    }

    [Test]
    public async Task Load_StartsEveryWeightLayerOnACacheLine()
    {
        var network = TestNetworks.Random(seed: 1);
        var layerAddresses = new List<nint>();
        foreach (ref readonly var layer in network.FeatureWeights)
        {
            layerAddresses.Add(Address(in layer));
        }

        for (var pieceCount = 2; pieceCount <= 32; pieceCount += 4)
        {
            var bucket = network.GetOutputBucket(pieceCount);
            layerAddresses.Add(Address(in bucket.UsWeights));
            layerAddresses.Add(Address(in bucket.ThemWeights));
        }

        await Assert.That(layerAddresses.Count(address => address % 64 != 0)).IsEqualTo(0);
    }

    [Test]
    public async Task Load_WithOutputWeightsAtTheBound_Loads()
    {
        var values = new short[BulletFileLength / sizeof(short)];
        values[OutputWeightsIndex] = Network.MaxOutputWeight;
        values[OutputBiasIndex - 1] = -Network.MaxOutputWeight;

        var network = TestNetworks.Load(values);

        await Assert.That(network.GetOutputBucket(2).UsWeights[0]).IsEqualTo(Network.MaxOutputWeight);
        await Assert.That(network.GetOutputBucket(32).ThemWeights[HiddenSize - 1]).IsEqualTo((short)-Network.MaxOutputWeight);
    }

    private static nint Address(ref readonly HiddenLayer layer) =>
        Unsafe.ByteOffset(ref Unsafe.NullRef<byte>(), ref Unsafe.As<HiddenLayer, byte>(ref Unsafe.AsRef(in layer)));
}
