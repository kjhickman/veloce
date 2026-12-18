using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Veloce.Runner.Spsa;

internal sealed record SpsaParameter(string Name, int Default, int Min, int Max, int Start)
{
    [JsonIgnore]
    public int Range => Max - Min;

    [JsonIgnore]
    public bool IsValid => Name is { Length: > 0 } && Min < Max && Default >= Min && Default <= Max && Start >= Min && Start <= Max;
}

internal sealed record SpsaGains(double LearningRate, long ScheduledPairs, double Alpha, double Gamma, double StabilityFraction)
{
    public const double DefaultLearningRate = 0.002;
    public const int StepsPerRange = 20;

    public static SpsaGains Create(double learningRate, long scheduledPairs) => new(learningRate, scheduledPairs, 0.602, 0.101, 0.1);

    [JsonIgnore]
    public double Stability => StabilityFraction * ScheduledPairs;

    [JsonIgnore]
    public bool IsValid => double.IsFinite(LearningRate) && LearningRate > 0 && ScheduledPairs >= 1
        && double.IsFinite(Alpha) && Alpha > 0 && double.IsFinite(Gamma) && Gamma >= 0
        && double.IsFinite(StabilityFraction) && StabilityFraction >= 0;

    public double Step(SpsaParameter parameter, long k) => (double)parameter.Range / StepsPerRange * Math.Pow(k, -Gamma);

    public double Gain(SpsaParameter parameter, long k)
    {
        var endStep = Step(parameter, ScheduledPairs);
        return LearningRate * endStep * endStep * Math.Pow((Stability + ScheduledPairs) / (Stability + k), Alpha);
    }
}

internal readonly record struct SpsaDraw(ulong Seed, long Batch)
{
    private const ulong SignStream = 0;
    private const ulong RoundingStream = 1;
    private const ulong OpeningStream = 2;

    public ulong OpeningSeed => Bits(OpeningStream, 0);

    public int Sign(int parameter) => Bits(SignStream, parameter) >> 63 == 0 ? -1 : 1;

    public double Unit(int parameter) => (Bits(RoundingStream, parameter) >> 11) * (1.0 / (1UL << 53));

    private ulong Bits(ulong stream, int index) => Mix(Mix(Mix(Mix(Seed) + (ulong)Batch) + stream) + (ulong)index);

    private static ulong Mix(ulong value)
    {
        value += 0x9E3779B97F4A7C15;
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EB;
        return value ^ (value >> 31);
    }
}

internal sealed record BatchScore(int Wins, int Losses, int Draws)
{
    public static BatchScore Zero { get; } = new(0, 0, 0);

    [JsonIgnore]
    public int Games => Wins + Losses + Draws;

    public BatchScore Add(BatchScore other) => new(Wins + other.Wins, Losses + other.Losses, Draws + other.Draws);
}

internal sealed record SpsaPerturbation(long Batch, long K, ImmutableArray<int> Signs, ImmutableArray<int> Plus, ImmutableArray<int> Minus);

internal static class SpsaMath
{
    public const int StalenessDivisor = 8;

    public static ImmutableArray<double> Start(ImmutableArray<SpsaParameter> parameters) =>
        [.. parameters.Select(parameter => (double)parameter.Start)];

    public static ImmutableArray<int> Rounded(ImmutableArray<SpsaParameter> parameters, ImmutableArray<double> theta) =>
        [.. parameters.Select((parameter, i) => (int)Math.Clamp(Math.Round(theta[i], MidpointRounding.AwayFromZero), parameter.Min, parameter.Max))];

    public static SpsaPerturbation Perturb(ImmutableArray<SpsaParameter> parameters, SpsaGains gains, ImmutableArray<double> theta,
        ulong seed, long batch, long k)
    {
        var draw = new SpsaDraw(seed, batch);
        var signs = ImmutableArray.CreateBuilder<int>(parameters.Length);
        var plus = ImmutableArray.CreateBuilder<int>(parameters.Length);
        var minus = ImmutableArray.CreateBuilder<int>(parameters.Length);
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            var sign = draw.Sign(i);
            var offset = gains.Step(parameter, k) * sign;
            var unit = draw.Unit(i);
            signs.Add(sign);
            plus.Add(RoundStochastically(theta[i] + offset, unit, parameter));
            minus.Add(RoundStochastically(theta[i] - offset, unit, parameter));
        }

        return new SpsaPerturbation(batch, k, signs.MoveToImmutable(), plus.MoveToImmutable(), minus.MoveToImmutable());
    }

    public static ImmutableArray<double> Update(ImmutableArray<SpsaParameter> parameters, SpsaGains gains, ImmutableArray<double> theta,
        SpsaPerturbation perturbation, BatchScore score)
    {
        var updated = ImmutableArray.CreateBuilder<double>(parameters.Length);
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            if (perturbation.Plus[i] == perturbation.Minus[i])
            {
                updated.Add(theta[i]);
                continue;
            }

            var move = gains.Gain(parameter, perturbation.K) / gains.Step(parameter, perturbation.K)
                * (score.Wins - score.Losses) * perturbation.Signs[i];
            updated.Add(Math.Clamp(theta[i] + move, parameter.Min, parameter.Max));
        }

        return updated.MoveToImmutable();
    }

    public static ImmutableArray<int> PartitionSlots(int concurrency, long totalPairs, int batchPairs)
    {
        var inFlight = (int)Math.Clamp(totalPairs / ((long)StalenessDivisor * batchPairs), 1, concurrency);
        var gamesPerBatch = 2 * batchPairs;
        return [.. Enumerable.Range(0, inFlight)
            .Select(slot => Math.Min(gamesPerBatch, concurrency / inFlight + (slot < concurrency % inFlight ? 1 : 0)))];
    }

    private static int RoundStochastically(double value, double unit, SpsaParameter parameter)
    {
        var floor = Math.Floor(value);
        return (int)Math.Clamp(floor + (unit < value - floor ? 1 : 0), parameter.Min, parameter.Max);
    }
}
