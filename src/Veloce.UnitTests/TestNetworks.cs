using System.Buffers.Binary;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;

namespace Veloce.UnitTests;

internal static class TestNetworks
{
    public const int OutputWeightsStart = (Network.InputCount + 1) * Network.HiddenSize;
    public const int OutputBiasStart = OutputWeightsStart + 2 * Network.HiddenSize * Network.OutputBucketCount;

    private const int MaxFeatureWeight = 505;
    private const int MaxOutputWeight = 127;
    private const int MaxOutputBias = 32_313;

    public static Network Random(int seed) => Network.Load(new MemoryStream(RandomFile(seed)));

    public static byte[] RandomFile(int seed)
    {
        var random = new Random(seed);
        var values = new short[Network.FileLength / sizeof(short)];
        for (var i = 0; i < OutputWeightsStart; i++)
        {
            values[i] = (short)random.Next(-MaxFeatureWeight, MaxFeatureWeight + 1);
        }

        for (var bucket = 0; bucket < Network.OutputBucketCount; bucket++)
        {
            var start = OutputWeightsStart + bucket * 2 * Network.HiddenSize;
            foreach (ref var weight in values.AsSpan(start, 2 * Network.HiddenSize))
            {
                weight = (short)random.Next(-MaxOutputWeight, MaxOutputWeight + 1);
            }

            values[OutputBiasStart + bucket] = (short)random.Next(-MaxOutputBias, MaxOutputBias + 1);
        }

        return Bytes(values);
    }

    public static Network Load(ReadOnlySpan<short> values)
    {
        return Network.Load(new MemoryStream(Bytes(values)));
    }

    public static byte[] ConstantEvalScaleFile()
    {
        var values = new short[Network.FileLength / sizeof(short)];
        values.AsSpan(OutputBiasStart, Network.OutputBucketCount).Fill(Network.QA * Network.QB);
        return Bytes(values);
    }

    public static byte[] MaterialFile()
    {
        const int pawnNearHundredCentipawns = 2_260;
        const int neurons = pawnNearHundredCentipawns / Network.EvalScale;
        const short linearRangeMidpoint = Network.QA / 2;
        const int sideFeatures = FeatureTable.Chess768Count / 2;
        ReadOnlySpan<short> pieceUnits = [3, 9, 10, 15, 27, 0];
        var values = new short[Network.FileLength / sizeof(short)];
        for (var feature = 0; feature < Network.InputCount; feature++)
        {
            var featureInBucket = feature % FeatureTable.Chess768Count;
            var units = pieceUnits[featureInBucket % sideFeatures / FeatureTable.SquareCount];
            values.AsSpan(feature * Network.HiddenSize, neurons).Fill(featureInBucket < sideFeatures ? units : (short)-units);
        }

        values.AsSpan(Network.InputCount * Network.HiddenSize, neurons).Fill(linearRangeMidpoint);
        for (var bucket = 0; bucket < Network.OutputBucketCount; bucket++)
        {
            var start = OutputWeightsStart + bucket * 2 * Network.HiddenSize;
            values.AsSpan(start, neurons).Fill(MaxOutputWeight);
            values.AsSpan(start + Network.HiddenSize, neurons).Fill(-MaxOutputWeight);
        }

        return Bytes(values);
    }

    public static byte[] SaturatedFile(short outputWeight)
    {
        var values = new short[Network.FileLength / sizeof(short)];
        values.AsSpan(Network.InputCount * Network.HiddenSize, Network.HiddenSize).Fill(Network.QA);
        values.AsSpan(OutputWeightsStart, OutputBiasStart - OutputWeightsStart).Fill(outputWeight);
        return Bytes(values);
    }

    public static VeloceEngine MaterialEngine() => Engine(MaterialFile());

    public static VeloceEngine Engine(byte[] networkFile)
    {
        using var file = new TempFile(networkFile);
        var engine = new VeloceEngine();
        engine.LoadNetwork(file.Path);
        return engine;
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
