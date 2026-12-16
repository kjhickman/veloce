using System.Runtime.InteropServices;

namespace Veloce.Evaluation.Nnue;

internal sealed class Network
{
    public const int HiddenSize = 1024;
    public const int InputCount = FeatureTable.Chess768Count * FeatureTable.BucketCount;
    public const int OutputBucketCount = 8;
    public const int QA = 255;
    public const int QB = 64;
    public const short MaxOutputWeight = short.MaxValue / QA;
    public const int EvalScale = (int)(TrainingEvalScale * GainOverFittedScale / OutputPerPestoCentipawn + 0.5);
    public const int FileLength = (OutputBiasOffset + OutputBucketCount * sizeof(short) + FileAlignment - 1) / FileAlignment * FileAlignment;

    private const int TrainingEvalScale = 400;
    private const double OutputPerPestoCentipawn = 3.5111;
    private const double GainOverFittedScale = 1.52;
    private const int LayerCount = InputCount + 1 + 2 * OutputBucketCount;
    private const int OutputBiasOffset = LayerCount * HiddenSize * sizeof(short);
    private const int FileAlignment = 64;

    private readonly HiddenLayer[] _featureWeights;
    private readonly HiddenLayer _featureBias;
    private readonly OutputBucket[] _outputBuckets = new OutputBucket[OutputBucketCount];

    private Network(ReadOnlySpan<HiddenLayer> layers, ReadOnlySpan<short> outputBiases)
    {
        _featureWeights = layers[..InputCount].ToArray();
        _featureBias = layers[InputCount];
        for (var bucket = 0; bucket < OutputBucketCount; bucket++)
        {
            var row = InputCount + 1 + 2 * bucket;
            _outputBuckets[bucket] = new OutputBucket(layers[row], layers[row + 1], outputBiases[bucket]);
        }
    }

    public ReadOnlySpan<HiddenLayer> FeatureWeights => _featureWeights;

    public ref readonly HiddenLayer FeatureBias => ref _featureBias;

    public ref readonly OutputBucket GetOutputBucket(int pieceCount) => ref _outputBuckets[(pieceCount - 2) / (32 / OutputBucketCount)];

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
        var layers = MemoryMarshal.Cast<byte, HiddenLayer>(bytes[..OutputBiasOffset]);
        ValidateOutputWeights(layers[(InputCount + 1)..]);
        return new Network(
            layers,
            MemoryMarshal.Cast<byte, short>(bytes.Slice(OutputBiasOffset, OutputBucketCount * sizeof(short))));
    }

    private static void ValidateOutputWeights(ReadOnlySpan<HiddenLayer> outputLayers)
    {
        foreach (var weight in MemoryMarshal.Cast<HiddenLayer, short>(outputLayers))
        {
            if (weight < -MaxOutputWeight || weight > MaxOutputWeight)
            {
                throw new InvalidDataException(
                    $"NNUE output weight {weight} is outside the supported bound of +/-{MaxOutputWeight}.");
            }
        }
    }

    private static Network LoadEmbedded()
    {
        using var stream = typeof(Network).Assembly.GetManifestResourceStream("Veloce.default.nnue")!;
        return Load(stream);
    }

    internal readonly struct OutputBucket(HiddenLayer usWeights, HiddenLayer themWeights, short bias)
    {
        public readonly HiddenLayer UsWeights = usWeights;
        public readonly HiddenLayer ThemWeights = themWeights;
        public readonly short Bias = bias;
    }
}
