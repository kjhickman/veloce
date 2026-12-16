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

    private readonly CacheAlignedArray<HiddenLayer> _featureWeights = new(InputCount);
    private readonly HiddenLayer _featureBias;
    private readonly CacheAlignedArray<HiddenLayer> _outputWeights = new(2 * OutputBucketCount);
    private readonly short[] _outputBiases;

    private Network(ReadOnlySpan<HiddenLayer> layers, ReadOnlySpan<short> outputBiases)
    {
        layers[..InputCount].CopyTo(_featureWeights.AsSpan());
        _featureBias = layers[InputCount];
        layers[(InputCount + 1)..].CopyTo(_outputWeights.AsSpan());
        _outputBiases = outputBiases.ToArray();
    }

    public ReadOnlySpan<HiddenLayer> FeatureWeights => _featureWeights.AsSpan();

    public ref readonly HiddenLayer FeatureBias => ref _featureBias;

    public OutputBucket GetOutputBucket(int pieceCount)
    {
        var bucket = (pieceCount - 2) / (32 / OutputBucketCount);
        return new OutputBucket(in _outputWeights[2 * bucket], in _outputWeights[2 * bucket + 1], _outputBiases[bucket]);
    }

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
        foreach (var weight in MemoryMarshal.Cast<HiddenLayer, short>(layers[(InputCount + 1)..]))
        {
            if (Math.Abs((int)weight) > MaxOutputWeight)
            {
                throw new InvalidDataException($"NNUE output weights must be within ±{MaxOutputWeight}, but this file has {weight}.");
            }
        }

        return new Network(layers, MemoryMarshal.Cast<byte, short>(bytes.Slice(OutputBiasOffset, OutputBucketCount * sizeof(short))));
    }

    private static Network LoadEmbedded()
    {
        using var stream = typeof(Network).Assembly.GetManifestResourceStream("Veloce.default.nnue")!;
        return Load(stream);
    }

    internal readonly ref struct OutputBucket
    {
        public readonly ref readonly HiddenLayer UsWeights;
        public readonly ref readonly HiddenLayer ThemWeights;
        public readonly short Bias;

        public OutputBucket(ref readonly HiddenLayer usWeights, ref readonly HiddenLayer themWeights, short bias)
        {
            UsWeights = ref usWeights;
            ThemWeights = ref themWeights;
            Bias = bias;
        }
    }
}
