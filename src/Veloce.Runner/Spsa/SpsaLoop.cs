using System.Collections.Immutable;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;

namespace Veloce.Runner.Spsa;

internal interface ISpsaMachine
{
    string EnginePath { get; }
    string BookPath { get; }
    DateTimeOffset? Deadline { get; }
    TimeSpan LaunchSpacing { get; }
    Task RequireBookAsync(OpeningBook book, CancellationToken ct);
    Task<ChildExit> CheckComplianceAsync(Action<RunLine> onLine, CancellationToken ct);
    IChildConversation StartEngine();
    Task<SpsaBatchOutput> RunBatchAsync(long batch, ImmutableArray<string> arguments, CancellationToken ct);
}

internal sealed record SpsaLoopEnd(SpsaStop Stop, SpsaProgress Progress);

internal sealed class SpsaLoop(TimeProvider time)
{
    private const int RememberedBatches = 50;
    private const double DrainSafety = 1.25;

    public static int FailureLimit(int inFlight) => Math.Max(4, inFlight);

    public async Task<SpsaLoopEnd> RunAsync(SpsaPlan plan, SpsaProgress start, long pairCap, ImmutableArray<int> slots,
        ISpsaMachine machine, SpsaSessionWriter writer, CancellationToken ct)
    {
        var progress = start;
        var nextBatch = start.NextBatch;
        var freeSlots = new Stack<int>(slots.Reverse());
        var flights = new Dictionary<Task<SpsaBatchOutput>, Flight>();
        var recentSeconds = new Queue<double>();
        var pairsInFlight = 0L;
        var consecutiveLost = 0;
        using var flying = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await LaunchAsync(applied: null);
            while (flights.Count > 0)
            {
                var done = await Task.WhenAny(flights.Keys);
                flights.Remove(done, out var flight);
                pairsInFlight -= flight!.Pairs;
                freeSlots.Push(flight.Slot);
                if (ct.IsCancellationRequested)
                    break;

                SpsaBatchRecord? applied = null;
                switch (await ReadAsync(done, flight.Pairs))
                {
                    case BatchReading.Played played:
                        consecutiveLost = 0;
                        var seconds = (time.GetUtcNow() - flight.StartedAt).TotalSeconds;
                        recentSeconds.Enqueue(seconds);
                        if (recentSeconds.Count > RememberedBatches)
                            recentSeconds.Dequeue();

                        var perturbation = flight.Perturbation;
                        progress = progress with
                        {
                            Theta = SpsaMath.Update(plan.Parameters, plan.Gains, progress.Theta, perturbation, played.Score),
                            PairsApplied = progress.PairsApplied + flight.Pairs,
                            TotalScore = progress.TotalScore.Add(played.Score)
                        };
                        applied = new SpsaBatchRecord(perturbation.Batch, perturbation.K, flight.Pairs, flight.Concurrency,
                            perturbation.Signs, perturbation.Plus, perturbation.Minus, played.Score, seconds);
                        break;
                    case BatchReading.Lost lost:
                        writer.Diagnostic(Invariant($"batch {flight.Perturbation.Batch} lost: {lost.Reason}"));
                        if (++consecutiveLost >= FailureLimit(slots.Length))
                            throw new RunnerException(Invariant($"{consecutiveLost} consecutive batches were lost. The last one: {lost.Reason}"));
                        break;
                }

                await LaunchAsync(applied);
            }
        }
        finally
        {
            flying.Cancel();
            foreach (var flight in flights.Keys)
            {
                try
                {
                    await flight;
                }
                catch (Exception ex) when (ex is OperationCanceledException or RunnerException or IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        var stop = progress.PairsApplied >= pairCap ? SpsaStop.ReachedCap
            : ct.IsCancellationRequested && !(machine.Deadline <= time.GetUtcNow()) ? SpsaStop.Canceled
            : SpsaStop.LeaseEnding;
        return new SpsaLoopEnd(stop, progress);

        async Task LaunchAsync(SpsaBatchRecord? applied)
        {
            var launches = new List<(int Slot, int Pairs)>();
            var planned = 0L;
            while (freeSlots.Count > 0 && progress.PairsApplied + pairsInFlight + planned < pairCap && !ct.IsCancellationRequested
                && !LeaseEnding(time.GetUtcNow(), machine.Deadline, recentSeconds))
            {
                var pairs = (int)Math.Min(plan.BatchPairs, pairCap - progress.PairsApplied - pairsInFlight - planned);
                launches.Add((freeSlots.Pop(), pairs));
                planned += pairs;
            }

            var reserved = Math.Max(progress.NextBatch, nextBatch + launches.Count);
            if (applied is not null || reserved != progress.NextBatch)
            {
                progress = progress with { NextBatch = reserved };
                writer.Append(new SpsaJournalEntry(writer.Session.Number, time.GetUtcNow(), applied, progress.PairsApplied,
                    progress.NextBatch, progress.TotalScore, progress.Theta));
            }

            if (applied is not null)
                writer.Diagnostic(Invariant(
                    $"batch {applied.Index} (k {applied.K}): W {applied.Score.Wins} L {applied.Score.Losses} D {applied.Score.Draws}, {2 * progress.PairsApplied} of {2 * pairCap} games"));

            for (var i = 0; i < launches.Count; i++)
            {
                if (i > 0 && machine.LaunchSpacing > TimeSpan.Zero)
                {
                    try
                    {
                        await Task.Delay(machine.LaunchSpacing, time, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }

                if (ct.IsCancellationRequested)
                    return;

                var (slot, pairs) = launches[i];
                var perturbation = SpsaMath.Perturb(plan.Parameters, plan.Gains, progress.Theta, plan.Seed, nextBatch, progress.PairsApplied + 1);
                var concurrency = Math.Min(slot, 2 * pairs);
                var arguments = SpsaBatch.Arguments(plan, machine.EnginePath, machine.BookPath, perturbation, pairs, concurrency);
                flights.Add(machine.RunBatchAsync(nextBatch, arguments, flying.Token), new Flight(perturbation, pairs, slot, concurrency, time.GetUtcNow()));
                pairsInFlight += pairs;
                nextBatch++;
            }
        }
    }

    internal static bool LeaseEnding(DateTimeOffset now, DateTimeOffset? deadline, IReadOnlyCollection<double> recentSeconds) =>
        deadline is { } end && (now >= end || (recentSeconds.Count > 0 && now + TimeSpan.FromSeconds(DrainSafety * recentSeconds.Max()) > end));

    private static async Task<BatchReading> ReadAsync(Task<SpsaBatchOutput> done, int pairs)
    {
        try
        {
            return SpsaBatch.Read(await done, pairs);
        }
        catch (Exception ex) when (ex is RunnerException or IOException or UnauthorizedAccessException)
        {
            return new BatchReading.Lost(ex.Message);
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private sealed record Flight(SpsaPerturbation Perturbation, int Pairs, int Slot, int Concurrency, DateTimeOffset StartedAt);
}
