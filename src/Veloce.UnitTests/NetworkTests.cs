using System.Runtime.InteropServices;
using Veloce.Evaluation.Nnue;

namespace Veloce.UnitTests;

public class NetworkTests
{
    private const int BulletFileLength = 394_816;
    private const int HiddenSize = 256;
    private const int FeatureBiasByteOffset = 393_216;
    private const int OutputWeightsByteOffset = 393_728;
    private const int OutputBiasByteOffset = 394_752;

    [Test]
    public async Task Load_WithBulletQuantisedLayout_ReadsEachSection()
    {
        var values = new short[BulletFileLength / sizeof(short)];
        var outputBiasIndex = OutputBiasByteOffset / sizeof(short);
        for (var i = 0; i <= outputBiasIndex; i++)
        {
            values[i] = (short)i;
        }

        var network = TestNetworks.Load(values);

        var featureWeightsMatch = MemoryMarshal.Cast<HiddenLayer, short>(network.FeatureWeights)
            .SequenceEqual(values.AsSpan(0, FeatureBiasByteOffset / sizeof(short)));
        var featureBiasMatches = ((ReadOnlySpan<short>)network.FeatureBias)
            .SequenceEqual(values.AsSpan(FeatureBiasByteOffset / sizeof(short), HiddenSize));
        var usOutputWeightsMatch = ((ReadOnlySpan<short>)network.UsOutputWeights)
            .SequenceEqual(values.AsSpan(OutputWeightsByteOffset / sizeof(short), HiddenSize));
        var themOutputWeightsMatch = ((ReadOnlySpan<short>)network.ThemOutputWeights)
            .SequenceEqual(values.AsSpan(OutputWeightsByteOffset / sizeof(short) + HiddenSize, HiddenSize));

        await Assert.That(featureWeightsMatch).IsTrue();
        await Assert.That(featureBiasMatches).IsTrue();
        await Assert.That(usOutputWeightsMatch).IsTrue();
        await Assert.That(themOutputWeightsMatch).IsTrue();
        await Assert.That(network.OutputBias).IsEqualTo(values[outputBiasIndex]);
    }

    [Test]
    [Arguments(0)]
    [Arguments(BulletFileLength - 1)]
    [Arguments(BulletFileLength + 1)]
    [Arguments(197_440)]
    public async Task Load_WhenLengthIsNotBulletQuantisedLength_ThrowsInvalidData(int length)
    {
        var stream = new MemoryStream(new byte[length]);

        await Assert.That(() => Network.Load(stream)).Throws<InvalidDataException>();
    }
}
