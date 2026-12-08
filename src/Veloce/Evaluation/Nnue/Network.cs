using System.Runtime.InteropServices;

namespace Veloce.Evaluation.Nnue;

internal sealed class Network
{
    public const int HiddenSize = 256;
    public const int InputCount = 768;
    public const int QA = 255;
    public const int QB = 64;
    public const int EvalScale = (int)(TrainingEvalScale / OutputPerPestoCentipawn + 0.5);
    public const int FileLength = (OutputBiasOffset + sizeof(short) + FileAlignment - 1) / FileAlignment * FileAlignment;

    private const int TrainingEvalScale = 400;
    private const double OutputPerPestoCentipawn = 4.4722;
    private const int LayerCount = InputCount + 3;
    private const int OutputBiasOffset = LayerCount * HiddenSize * sizeof(short);
    private const int FileAlignment = 64;

    private readonly HiddenLayer[] _featureWeights;
    private readonly HiddenLayer _featureBias;
    private readonly HiddenLayer _usOutputWeights;
    private readonly HiddenLayer _themOutputWeights;

    private Network(ReadOnlySpan<HiddenLayer> layers, short outputBias)
    {
        _featureWeights = layers[..InputCount].ToArray();
        _featureBias = layers[InputCount];
        _usOutputWeights = layers[InputCount + 1];
        _themOutputWeights = layers[InputCount + 2];
        OutputBias = outputBias;
    }

    public ReadOnlySpan<HiddenLayer> FeatureWeights => _featureWeights;

    public ref readonly HiddenLayer FeatureBias => ref _featureBias;

    public ref readonly HiddenLayer UsOutputWeights => ref _usOutputWeights;

    public ref readonly HiddenLayer ThemOutputWeights => ref _themOutputWeights;

    public short OutputBias { get; }

    public static Network Embedded { get; } = LoadEmbedded();

    public static Network Load(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        if (buffer.Length != FileLength)
        {
            throw new InvalidDataException($"An NNUE file must be {FileLength} bytes, but this file is {buffer.Length} bytes.");
        }

        var bytes = buffer.GetBuffer().AsSpan(0, FileLength);
        return new Network(
            MemoryMarshal.Cast<byte, HiddenLayer>(bytes[..OutputBiasOffset]),
            MemoryMarshal.Read<short>(bytes[OutputBiasOffset..]));
    }

    private static Network LoadEmbedded()
    {
        using var stream = typeof(Network).Assembly.GetManifestResourceStream("Veloce.default.nnue")!;
        return Load(stream);
    }
}
