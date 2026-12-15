using System.Collections.Immutable;
using System.Globalization;

namespace Veloce.Runner.Speed;

internal readonly record struct SpeedPair(long CandidateNps, long BaselineNps)
{
    public double Ratio => (double)CandidateNps / BaselineNps;
}

internal abstract record SpeedVerdict
{
    private SpeedVerdict() { }

    public sealed record Speedup : SpeedVerdict;
    public sealed record Slowdown : SpeedVerdict;
    public sealed record Inconclusive : SpeedVerdict;
}

internal sealed record SpeedJudgement(ImmutableArray<SpeedPair> Pairs, double MedianRatio, int Faster, int Slower, int Required,
    SpeedVerdict Verdict);

internal static class PairedSpeedRule
{
    public const double MinMedianRatio = 1.015;
    public const decimal MinAgreeingShare = 0.8m;

    public static SpeedJudgement Judge(ImmutableArray<SpeedPair> pairs)
    {
        if (pairs.IsDefaultOrEmpty)
            throw new ArgumentException("The paired speed rule needs at least one pair.", nameof(pairs));

        var ratios = pairs.Select(pair => pair.Ratio).ToArray();
        var medianRatio = Median(ratios);
        var faster = ratios.Count(ratio => ratio > 1);
        var slower = ratios.Count(ratio => ratio < 1);
        var required = (int)Math.Ceiling(MinAgreeingShare * pairs.Length);
        SpeedVerdict verdict = medianRatio >= MinMedianRatio && faster >= required ? new SpeedVerdict.Speedup()
            : medianRatio <= 1 / MinMedianRatio && slower >= required ? new SpeedVerdict.Slowdown()
            : new SpeedVerdict.Inconclusive();
        return new SpeedJudgement(pairs, medianRatio, faster, slower, required, verdict);
    }

    public static ImmutableArray<string> Report(SpeedJudgement judgement)
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        var runs = judgement.Pairs.Length;
        var required = judgement.Required;
        var candidateMedian = Describe("candidate", judgement.Pairs.Select(pair => (double)pair.CandidateNps));
        var baselineMedian = Describe("baseline", judgement.Pairs.Select(pair => (double)pair.BaselineNps));
        lines.Add(Invariant($"median difference: {(candidateMedian / baselineMedian - 1) * 100:+0.00;-0.00}%"));
        for (var i = 0; i < runs; i++)
            lines.Add(Invariant($"pair {i + 1} ratio: {judgement.Pairs[i].Ratio:0.0000}"));
        lines.Add(Invariant($"median ratio: {judgement.MedianRatio:0.0000}, candidate faster in {judgement.Faster}/{runs} pairs, slower in {judgement.Slower}/{runs}, {required} needed"));
        lines.Add(judgement.Verdict switch
        {
            SpeedVerdict.Speedup => Invariant($"speedup: median ratio is at least {MinMedianRatio} and the candidate is faster in at least {required} of {runs} pairs"),
            SpeedVerdict.Slowdown => Invariant($"slowdown: median ratio is at most 1/{MinMedianRatio} and the candidate is slower in at least {required} of {runs} pairs"),
            _ => Invariant($"inconclusive: needs median ratio of at least {MinMedianRatio} (or at most 1/{MinMedianRatio}) with at least {required} of {runs} pairs agreeing")
        });
        return lines.ToImmutable();

        double Describe(string name, IEnumerable<double> nps)
        {
            var sorted = nps.Order().ToArray();
            var median = Median(sorted);
            lines.Add(Invariant($"{name,-9}: median {median:N0} nps (min {sorted[0]:N0}, max {sorted[^1]:N0}, spread {sorted[^1] - sorted[0]:N0})"));
            return median;
        }
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
