using System.Collections.Immutable;
using Veloce.Runner.Spsa;

namespace Veloce.Runner.UnitTests.Spsa;

public class SpsaMathTests
{
    private const ulong Seed = 20261218;
    private static readonly SpsaParameter Margin = new("Tune_ReverseFutilityMargin", 80, 30, 330, 80);
    private static readonly SpsaParameter Wide = new("Tune_Wide", 100, 0, 200, 100);
    private static readonly SpsaParameter Depth = new("Tune_Depth", 3, 1, 6, 3);

    [Test]
    public async Task TheStepStartsAtATwentiethOfTheRangeAndDecaysWithTheIteration()
    {
        var gains = SpsaGains.Create(0.002, 30_000);

        await Assert.That(gains.Step(Margin, 1)).IsEqualTo(15.0).Within(1e-12);
        await Assert.That(gains.Step(Margin, 1000)).IsEqualTo(7.466056275).Within(1e-6);
    }

    [Test]
    [Arguments(0.002, 30_000L)]
    [Arguments(0.05, 2_000L)]
    public async Task TheGainOverTheSquaredStepAtTheScheduledEndIsTheLearningRate(double learningRate, long scheduledPairs)
    {
        var gains = SpsaGains.Create(learningRate, scheduledPairs);
        var endStep = gains.Step(Margin, scheduledPairs);

        await Assert.That(gains.Gain(Margin, scheduledPairs) / (endStep * endStep)).IsEqualTo(learningRate).Within(1e-12);
    }

    [Test]
    public async Task ABatchDrawIsAFunctionOfTheSeedAndTheBatchIndexOnly()
    {
        ImmutableArray<SpsaParameter> parameters = [Margin, Wide, Depth];
        var gains = SpsaGains.Create(0.002, 1000);
        ImmutableArray<double> theta = [80.3, 100.7, 3.4];

        var first = SpsaMath.Perturb(parameters, gains, theta, Seed, batch: 41, k: 17);
        var again = SpsaMath.Perturb(parameters, gains, [300, 5, 1], Seed, batch: 41, k: 900);
        var draws = Enumerable.Range(0, 64).Select(batch => string.Join(',', SpsaMath.Perturb(parameters, gains, theta, Seed, batch, 1).Signs));
        var otherSeed = Enumerable.Range(0, 64).Select(batch => string.Join(',', SpsaMath.Perturb(parameters, gains, theta, Seed + 1, batch, 1).Signs));

        await Assert.That(again.Signs.SequenceEqual(first.Signs)).IsTrue();
        await Assert.That(SpsaMath.Perturb(parameters, gains, theta, Seed, 41, 17).Plus.SequenceEqual(first.Plus)).IsTrue();
        await Assert.That(new SpsaDraw(Seed, 41).OpeningSeed).IsEqualTo(new SpsaDraw(Seed, 41).OpeningSeed);
        await Assert.That(new SpsaDraw(Seed, 41).OpeningSeed).IsNotEqualTo(new SpsaDraw(Seed, 42).OpeningSeed);
        await Assert.That(draws.Distinct().Count()).IsEqualTo(8);
        await Assert.That(draws.SequenceEqual(otherSeed)).IsFalse();
    }

    [Test]
    public async Task SignsAreBalancedAndIndependentAcrossBatchesAndParameters()
    {
        const int batches = 20_000;
        const int parameters = 4;
        var signs = new int[batches, parameters];
        for (var batch = 0; batch < batches; batch++)
            for (var parameter = 0; parameter < parameters; parameter++)
                signs[batch, parameter] = new SpsaDraw(Seed, batch).Sign(parameter);

        for (var parameter = 0; parameter < parameters; parameter++)
        {
            await Assert.That(Math.Abs(Mean(batch => signs[batch, parameter]))).IsLessThan(0.03);
            await Assert.That(Math.Abs(Mean(batch => signs[batch, parameter] * signs[batch + 1, parameter]))).IsLessThan(0.03);
        }

        for (var parameter = 0; parameter + 1 < parameters; parameter++)
        {
            await Assert.That(Math.Abs(Mean(batch => signs[batch, parameter] * signs[batch, parameter + 1]))).IsLessThan(0.03);
            await Assert.That(Math.Abs(Mean(batch => signs[batch, parameter + 1] * signs[batch + 1, parameter]))).IsLessThan(0.03);
        }

        static double Mean(Func<int, int> term) => Enumerable.Range(0, batches - 1).Average(term);
    }

    [Test]
    public async Task PlusAndMinusNeverSwapSidesWhenTheStepIsBelowOne()
    {
        ImmutableArray<SpsaParameter> parameters = [Depth];
        var gains = SpsaGains.Create(0.002, 1000);
        var distinct = 0;

        for (var batch = 0; batch < 5_000; batch++)
        {
            var theta = 2.0 + batch % 20 / 10.0;
            var perturbation = SpsaMath.Perturb(parameters, gains, [theta], Seed, batch, k: 1);
            var spread = (perturbation.Plus[0] - perturbation.Minus[0]) * perturbation.Signs[0];

            await Assert.That(spread).IsGreaterThanOrEqualTo(0);
            await Assert.That(spread).IsLessThanOrEqualTo(1);
            distinct += spread;
        }

        await Assert.That(distinct).IsGreaterThan(2_000);
        await Assert.That(distinct).IsLessThan(3_000);
    }

    [Test]
    public async Task StochasticRoundingKeepsTheExpectedPerturbationAtThetaPlusOrMinusTheStep()
    {
        ImmutableArray<SpsaParameter> parameters = [new("Tune_Small", 2, 0, 4, 2)];
        var gains = SpsaGains.Create(0.002, 1000);
        var perturbations = Enumerable.Range(0, 20_000).Select(batch => SpsaMath.Perturb(parameters, gains, [2.5], Seed, batch, k: 1)).ToList();

        var plus = perturbations.Average(perturbation => (perturbation.Plus[0] - 2.5) * perturbation.Signs[0]);
        var minus = perturbations.Average(perturbation => (perturbation.Minus[0] - 2.5) * perturbation.Signs[0]);

        await Assert.That(plus).IsEqualTo(0.2).Within(0.02);
        await Assert.That(minus).IsEqualTo(-0.2).Within(0.02);
    }

    [Test]
    [Arguments(30.0)]
    [Arguments(330.0)]
    public async Task PerturbedValuesStayInsideTheRange(double theta)
    {
        ImmutableArray<SpsaParameter> parameters = [Margin];
        var gains = SpsaGains.Create(0.002, 1000);

        foreach (var batch in Enumerable.Range(0, 200))
        {
            var perturbation = SpsaMath.Perturb(parameters, gains, [theta], Seed, batch, k: 1);

            await Assert.That(perturbation.Plus[0]).IsBetween(30, 330);
            await Assert.That(perturbation.Minus[0]).IsBetween(30, 330);
            await Assert.That(perturbation.Plus[0]).IsNotEqualTo(perturbation.Minus[0]);
        }
    }

    [Test]
    [Arguments(11, 8, 0.149321125)]
    [Arguments(8, 11, -0.149321125)]
    [Arguments(6, 6, 0.0)]
    public async Task TheUpdateMovesThetaTowardTheSideThatScoredBetter(int wins, int losses, double moveAlongTheSign)
    {
        ImmutableArray<SpsaParameter> parameters = [Wide];
        var gains = SpsaGains.Create(0.01, 1000);
        var perturbation = SpsaMath.Perturb(parameters, gains, [100], Seed, batch: 3, k: 1000);

        var updated = SpsaMath.Update(parameters, gains, [100], perturbation, new BatchScore(wins, losses, 16 - wins - losses));

        await Assert.That(updated[0]).IsEqualTo(100 + moveAlongTheSign * perturbation.Signs[0]).Within(1e-6);
    }

    [Test]
    public async Task TheUpdateUsesTheIterationTheBatchWasDispatchedAt()
    {
        ImmutableArray<SpsaParameter> parameters = [Wide];
        var gains = SpsaGains.Create(0.01, 1000);
        var early = new SpsaPerturbation(Batch: 0, K: 1, Signs: [1], Plus: [110], Minus: [90]);
        var late = early with { K = 1000 };

        var afterEarly = SpsaMath.Update(parameters, gains, [100], early, new BatchScore(1, 0, 1));
        var afterLate = SpsaMath.Update(parameters, gains, [100], late, new BatchScore(1, 0, 1));

        await Assert.That(afterEarly[0]).IsEqualTo(100.104307835).Within(1e-6);
        await Assert.That(afterLate[0]).IsEqualTo(100.049773708).Within(1e-6);
    }

    [Test]
    public async Task TheUpdateClampsThetaToTheRange()
    {
        ImmutableArray<SpsaParameter> parameters = [Wide];
        var gains = SpsaGains.Create(5, 10);
        var up = new SpsaPerturbation(Batch: 0, K: 1, Signs: [1], Plus: [200], Minus: [180]);
        var down = up with { Signs = [-1], Plus = [0], Minus = [20] };

        await Assert.That(SpsaMath.Update(parameters, gains, [199.5], up, new BatchScore(16, 0, 0))[0]).IsEqualTo(200.0);
        await Assert.That(SpsaMath.Update(parameters, gains, [0.5], down, new BatchScore(16, 0, 0))[0]).IsEqualTo(0.0);
    }

    [Test]
    public async Task AParameterWhosePlusAndMinusRoundedEqualKeepsItsTheta()
    {
        ImmutableArray<SpsaParameter> parameters = [Depth, Wide];
        var gains = SpsaGains.Create(0.01, 1000);
        var perturbation = new SpsaPerturbation(Batch: 0, K: 1, Signs: [1, 1], Plus: [3, 110], Minus: [3, 90]);

        var updated = SpsaMath.Update(parameters, gains, [3.2, 100], perturbation, new BatchScore(12, 2, 2));

        await Assert.That(updated[0]).IsEqualTo(3.2);
        await Assert.That(updated[1]).IsGreaterThan(100.5);
    }

    [Test]
    public async Task ASimulatedTuneMovesAMistunedParameterBackTowardItsOptimum()
    {
        const int pairsPerBatch = 8;
        const int scheduledPairs = 8000;
        ImmutableArray<SpsaParameter> parameters = [Margin with { Start = 300 }];
        var gains = SpsaGains.Create(0.05, scheduledPairs);
        var games = new Random(163);
        var theta = SpsaMath.Start(parameters);

        for (var batch = 0; batch < scheduledPairs / pairsPerBatch; batch++)
        {
            var perturbation = SpsaMath.Perturb(parameters, gains, theta, Seed, batch, k: batch * pairsPerBatch + 1);
            var plusWinChance = 1 / (1 + Math.Pow(10, (Strength(perturbation.Minus[0]) - Strength(perturbation.Plus[0])) / 400));
            var wins = Enumerable.Range(0, 2 * pairsPerBatch).Count(_ => games.NextDouble() < plusWinChance);
            theta = SpsaMath.Update(parameters, gains, theta, perturbation, new BatchScore(wins, 2 * pairsPerBatch - wins, 0));
        }

        await Assert.That(theta[0]).IsBetween(50, 110);

        static double Strength(int margin) => -Math.Abs(margin - 80);
    }

    [Test]
    [Arguments(63, 30_000L, 8, 63, 1, 1)]
    [Arguments(63, 2_000L, 8, 31, 2, 3)]
    [Arguments(31, 32L, 2, 2, 4, 4)]
    [Arguments(4, 8L, 8, 1, 4, 4)]
    [Arguments(63, 16L, 2, 1, 4, 4)]
    [Arguments(1, 30_000L, 8, 1, 1, 1)]
    public async Task InFlightBatchesAreCappedAtAnEighthOfTheTuneAndShareTheSlots(int concurrency, long totalPairs, int batchPairs,
        int inFlight, int fewestSlots, int mostSlots)
    {
        var slots = SpsaMath.PartitionSlots(concurrency, totalPairs, batchPairs);

        await Assert.That(slots.Length).IsEqualTo(inFlight);
        await Assert.That(slots.Min()).IsEqualTo(fewestSlots);
        await Assert.That(slots.Max()).IsEqualTo(mostSlots);
        await Assert.That(slots.Sum()).IsLessThanOrEqualTo(concurrency);
        await Assert.That((long)slots.Length * batchPairs * SpsaMath.StalenessDivisor <= totalPairs || slots.Length == 1).IsTrue();
    }

    [Test]
    public async Task RoundedValuesAreTheNearestIntegersInsideTheRange()
    {
        var rounded = SpsaMath.Rounded([Margin, Wide, Depth], [83.4, 100.5, 5.9]);

        await Assert.That(rounded.SequenceEqual([83, 101, 6])).IsTrue();
    }
}
