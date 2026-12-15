using System.Collections.Immutable;
using Veloce.Runner.Speed;

namespace Veloce.Runner.UnitTests.Speed;

public class PairedSpeedRuleTests
{
    [Test]
    [Arguments("identical", 9, 0, 0, 100_000, 100_000, "inconclusive")]
    [Arguments("8 of 9 at exactly the minimum ratio", 9, 8, 0, 101_500, 100_000, "speedup")]
    [Arguments("8 of 9 at exact mirror ratio", 9, 0, 8, 100_000, 101_500, "slowdown")]
    [Arguments("7 of 9 faster", 9, 7, 0, 101_500, 100_000, "inconclusive")]
    [Arguments("7 of 9 slower", 9, 0, 7, 100_000, 101_500, "inconclusive")]
    [Arguments("9 of 9 below minimum speedup ratio", 9, 9, 0, 101_499, 100_000, "inconclusive")]
    [Arguments("9 of 9 above minimum slowdown ratio", 9, 0, 9, 100_000, 101_499, "inconclusive")]
    public async Task JudgesPairsByMedianRatioAndAgreement(string _, int runs, int faster, int slower, long fastOrBase, long other, string verdict)
    {
        var pairs = Enumerable.Range(0, runs).Select(i => i < faster ? new SpeedPair(fastOrBase, other)
            : i < faster + slower ? new SpeedPair(fastOrBase, other)
            : new SpeedPair(100_000, 100_000)).ToImmutableArray();

        var judgement = PairedSpeedRule.Judge(pairs);

        await Assert.That(judgement.Verdict switch
        {
            SpeedVerdict.Speedup => "speedup",
            SpeedVerdict.Slowdown => "slowdown",
            _ => "inconclusive"
        }).IsEqualTo(verdict);
        await Assert.That(PairedSpeedRule.Report(judgement)[^1]).StartsWith(verdict + ": ");
    }

    [Test]
    public async Task RequiresAgreementInTheCeilingOfEightyPercentOfPairs()
    {
        for (var runs = 1; runs <= 35; runs++)
        {
            var judgement = PairedSpeedRule.Judge([.. Enumerable.Repeat(new SpeedPair(1, 1), runs)]);
            await Assert.That(judgement.Required).IsEqualTo((int)Math.Ceiling(0.8m * runs));
        }

        await Assert.That(() => PairedSpeedRule.Judge([])).Throws<ArgumentException>();
    }

    [Test]
    public async Task ReportKeepsTheRetiredScriptWording()
    {
        var judgement = PairedSpeedRule.Judge([new(1_010_000, 1_000_000), new(1_020_000, 1_000_000), new(990_000, 1_000_000)]);

        await Assert.That(string.Join('\n', PairedSpeedRule.Report(judgement))).IsEqualTo("""
            candidate: median 1,010,000 nps (min 990,000, max 1,020,000, spread 30,000)
            baseline : median 1,000,000 nps (min 1,000,000, max 1,000,000, spread 0)
            median difference: +1.00%
            pair 1 ratio: 1.0100
            pair 2 ratio: 1.0200
            pair 3 ratio: 0.9900
            median ratio: 1.0100, candidate faster in 2/3 pairs, slower in 1/3, 3 needed
            inconclusive: needs median ratio of at least 1.015 (or at most 1/1.015) with at least 3 of 3 pairs agreeing
            """);
    }

    [Test]
    public async Task SpeedupAndSlowdownLinesNameTheRuleTheyPassed()
    {
        var speedup = PairedSpeedRule.Report(PairedSpeedRule.Judge([.. Enumerable.Repeat(new SpeedPair(103_000, 100_000), 5)]));
        var slowdown = PairedSpeedRule.Report(PairedSpeedRule.Judge([.. Enumerable.Repeat(new SpeedPair(100_000, 103_000), 5)]));

        await Assert.That(speedup[^1]).IsEqualTo("speedup: median ratio is at least 1.015 and the candidate is faster in at least 4 of 5 pairs");
        await Assert.That(slowdown[^1]).IsEqualTo("slowdown: median ratio is at most 1/1.015 and the candidate is slower in at least 4 of 5 pairs");
        await Assert.That(slowdown[2]).IsEqualTo("median difference: -2.91%");
    }
}
