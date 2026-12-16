using Veloce.Engine;

namespace Veloce.UnitTests;

public class TimeBudgetTests
{
    [Test]
    [Arguments(8_000L, 0L, 4, 0, 950_000L, 1_900L)]
    [Arguments(60_000L, 1_000L, null, 0, 1_850_000L, 3_700L)]
    [Arguments(30_000L, 500L, null, 0, 912_500L, 1_825L)]
    [Arguments(10_000L, 0L, 5, 0, 950_000L, 1_900L)]
    [Arguments(60_000L, 0L, null, 0, 1_475_000L, 2_950L)]
    [Arguments(3_000_000_000L, 0L, null, 0, 74_999_975_000L, 149_999_950L)]
    [Arguments(30_000_000_000L, 0L, null, 0, 749_999_975_000L, 1_499_999_950L)]
    [Arguments(3_000_000_000L, 0L, 1, 0, 1_499_999_500_000L, 2_999_999_000L)]
    [Arguments(long.MaxValue, long.MaxValue, 1, 0, 461_168_601_842_738_500L, 922_337_203_685_477L)]
    [Arguments(1_000L, long.MaxValue, null, 0, 475_000L, 950L)]
    [Arguments(60_000L, long.MaxValue, null, 0, 29_500_000L, 59_000L)]
    [Arguments(0L, 0L, null, 0, 500L, 1L)]
    [Arguments(1_500L, 0L, null, 1_000, 11_500L, 23L)]
    [Arguments(2_000L, 100_000L, null, 1_000, 475_000L, 950L)]
    [Arguments(800L, 0L, null, 1_000, 500L, 1L)]
    [Arguments(3_000L, 0L, null, 5_000, 500L, 1L)]
    [Arguments(8_000L, 0L, 4, 10, 948_500L, 1_897L)]
    [Arguments(60_000L, 0L, null, 1_000, 1_450_000L, 2_900L)]
    public async Task ClockAllocate_SplitsTheMoveBudgetIntoHalfSoftAndHard(long remaining, long increment, int? movesToGo, int moveOverhead, long softMicroseconds, long hardMilliseconds)
    {
        var budget = TimeBudget.Clock.Allocate(remaining, increment, movesToGo, moveOverhead);

        await Assert.That(budget).IsEqualTo(new TimeBudget.Clock(TimeSpan.FromMicroseconds(softMicroseconds), TimeSpan.FromMilliseconds(hardMilliseconds)));
    }

    [Test]
    [Arguments(-5_000L, 0L, null, 0, 500L, 1L)]
    [Arguments(long.MinValue, 0L, null, 10, 500L, 1L)]
    [Arguments(60_000L, -1_000L, null, 0, 1_475_000L, 2_950L)]
    [Arguments(60_000L, long.MinValue, null, 0, 1_475_000L, 2_950L)]
    [Arguments(1_500L, 0L, null, -1_000, 35_500L, 71L)]
    [Arguments(long.MaxValue, 0L, null, int.MinValue, 461_168_601_842_738_500L, 922_337_203_685_477L)]
    [Arguments(60_000L, 0L, 0, 0, 29_500_000L, 59_000L)]
    public async Task ClockAllocate_ClampsOutOfRangeInputs(long remaining, long increment, int? movesToGo, int moveOverhead, long softMicroseconds, long hardMilliseconds)
    {
        var budget = TimeBudget.Clock.Allocate(remaining, increment, movesToGo, moveOverhead);

        await Assert.That(budget).IsEqualTo(new TimeBudget.Clock(TimeSpan.FromMicroseconds(softMicroseconds), TimeSpan.FromMilliseconds(hardMilliseconds)));
    }

    [Test]
    [Arguments(60_000L, 0L, null, 0, 1_843_500L, 3_687L)]
    [Arguments(60_000L, 1_000L, null, 0, 2_312_500L, 4_625L)]
    [Arguments(60_000L, 0L, 1, 0, 29_500_000L, 59_000L)]
    public async Task ClockAllocate_WithPonder_AddsQuarterBonusWithinUsableTime(long remaining, long increment, int? movesToGo, int moveOverhead, long softMicroseconds, long hardMilliseconds)
    {
        var budget = TimeBudget.Clock.Allocate(remaining, increment, movesToGo, moveOverhead, ponder: true);

        await Assert.That(budget).IsEqualTo(new TimeBudget.Clock(TimeSpan.FromMicroseconds(softMicroseconds), TimeSpan.FromMilliseconds(hardMilliseconds)));
    }

    [Test]
    [Arguments(250L, 250L)]
    [Arguments(3_000_000_000L, 3_000_000_000L)]
    [Arguments(long.MaxValue, 922_337_203_685_477L)]
    [Arguments(-1L, 0L)]
    [Arguments(long.MinValue, 0L)]
    public async Task FixedFromMilliseconds_ClampsToTheTimeSpanRange(long milliseconds, long expectedMilliseconds)
    {
        await Assert.That(TimeBudget.Fixed.FromMilliseconds(milliseconds)).IsEqualTo(new TimeBudget.Fixed(TimeSpan.FromMilliseconds(expectedMilliseconds)));
    }

    [Test]
    [Arguments(-1L)]
    [Arguments(-10_000L)]
    public async Task Clock_WithNegativeSoftLimit_Throws(long softTicks)
    {
        await Assert.That(() => new TimeBudget.Clock(Soft: TimeSpan.FromTicks(softTicks), Hard: TimeSpan.FromMinutes(1))).Throws<ArgumentOutOfRangeException>();
    }
}
