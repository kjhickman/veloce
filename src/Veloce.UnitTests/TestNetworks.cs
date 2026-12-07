using System.Buffers.Binary;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;

namespace Veloce.UnitTests;

internal static class TestNetworks
{
    public const int OutputWeightsStart = (Network.InputCount + 1) * Network.HiddenSize;
    public const int OutputBiasIndex = OutputWeightsStart + 2 * Network.HiddenSize;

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

        for (var i = OutputWeightsStart; i < OutputBiasIndex; i++)
        {
            values[i] = (short)random.Next(-MaxOutputWeight, MaxOutputWeight + 1);
        }

        values[OutputBiasIndex] = (short)random.Next(-MaxOutputBias, MaxOutputBias + 1);
        return Bytes(values);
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

    public static byte[] MaterialFile()
    {
        const int pawnNearHundredCentipawns = 2_260;
        const int neurons = pawnNearHundredCentipawns / Network.EvalScale;
        const short linearRangeMidpoint = Network.QA / 2;
        const int sideFeatures = Network.InputCount / 2;
        const int squares = 64;
        ReadOnlySpan<short> pieceUnits = [3, 9, 10, 15, 27, 0];
        var values = new short[Network.FileLength / sizeof(short)];
        for (var feature = 0; feature < Network.InputCount; feature++)
        {
            var units = pieceUnits[feature % sideFeatures / squares];
            values.AsSpan(feature * Network.HiddenSize, neurons).Fill(feature < sideFeatures ? units : (short)-units);
        }

        values.AsSpan(Network.InputCount * Network.HiddenSize, neurons).Fill(linearRangeMidpoint);
        values.AsSpan(OutputWeightsStart, neurons).Fill(MaxOutputWeight);
        values.AsSpan(OutputWeightsStart + Network.HiddenSize, neurons).Fill(-MaxOutputWeight);
        return Bytes(values);
    }

    public static byte[] SaturatedFile(short outputWeight)
    {
        var values = new short[Network.FileLength / sizeof(short)];
        values.AsSpan(Network.InputCount * Network.HiddenSize, Network.HiddenSize).Fill(Network.QA);
        values.AsSpan(OutputWeightsStart, 2 * Network.HiddenSize).Fill(outputWeight);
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
