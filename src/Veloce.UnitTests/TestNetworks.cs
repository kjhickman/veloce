using System.Buffers.Binary;
using Veloce.Evaluation.Nnue;

namespace Veloce.UnitTests;

internal static class TestNetworks
{
    public const int OutputWeightsStart = (Network.InputCount + 1) * Network.HiddenSize;
    public const int OutputBiasIndex = OutputWeightsStart + 2 * Network.HiddenSize;

    private const int MaxFeatureWeight = 505;
    private const int MaxOutputWeight = 127;
    private const int MaxOutputBias = 32_313;

    public static Network Random(int seed)
    {
        var random = new Random(seed);
        var values = new short[Network.FileLength / sizeof(short)];
        for (var i = 0; i < OutputWeightsStart; i++)
        {
            values[i] = (short)random.Next(-MaxFeatureWeight, MaxFeatureWeight + 1);
        }

        for (var i = OutputWeightsStart; i < OutputBiasIndex; i++)
        {
            values[i] = (short)random.Next(-MaxOutputWeight, MaxOutputWeight + 1);
        }

        values[OutputBiasIndex] = (short)random.Next(-MaxOutputBias, MaxOutputBias + 1);
        return Load(values);
    }

    public static Network Load(ReadOnlySpan<short> values)
    {
        return Network.Load(new MemoryStream(Bytes(values)));
    }

    public static byte[] ConstantEvalScaleFile()
    {
        var values = new short[Network.FileLength / sizeof(short)];
        values[OutputBiasIndex] = Network.QA * Network.QB;
        return Bytes(values);
    }

    private static byte[] Bytes(ReadOnlySpan<short> values)
    {
        var bytes = new byte[values.Length * sizeof(short)];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * sizeof(short)), values[i]);
        }

        return bytes;
    }
}
