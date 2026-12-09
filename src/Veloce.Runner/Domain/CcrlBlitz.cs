using System.Globalization;

namespace Veloce.Runner.Domain;

internal static class CcrlBlitz
{
    public const int ReferenceBenchMilliseconds = 2054;
    private const decimal ReferenceBaseSeconds = 120;
    private const decimal ReferenceIncrementSeconds = 1;

    public static TimeControl Equivalent(int benchMilliseconds)
    {
        var scale = (decimal)benchMilliseconds / ReferenceBenchMilliseconds;
        var baseSeconds = decimal.Round(ReferenceBaseSeconds * scale, 0, MidpointRounding.AwayFromZero);
        var incrementSeconds = decimal.Round(ReferenceIncrementSeconds * scale, 2, MidpointRounding.AwayFromZero);
        return TimeControl.Parse(string.Create(CultureInfo.InvariantCulture, $"{baseSeconds:0}+{incrementSeconds:0.##}"));
    }

    public static TimeControl DefaultTimeControl(Target target) => target switch
    {
        Target.Aws { Instance.LoadedStockfish10BenchMilliseconds: { } milliseconds } => Equivalent(milliseconds),
        Target.Aws aws => throw new UsageException(
            $"{aws.Instance.Name} has no CCRL Blitz calibration. Pass --tc, choose a calibrated --instance-type, or measure it with tools/ccrl-bench/README.md."),
        _ => throw new UsageException(
            $"Local gauntlets have no CCRL Blitz calibration. Pass --tc with 120+1 scaled by this machine's Stockfish 10 bench time / {ReferenceBenchMilliseconds} ms. See tools/ccrl-bench/README.md.")
    };
}
