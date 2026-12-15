using System.Globalization;
using Veloce.Runner.Domain;

namespace Veloce.Runner.Speed;

internal abstract record SpeedWorkload
{
    private SpeedWorkload() { }

    public abstract int Threads { get; }

    public static SpeedWorkload From(int threads) => threads switch
    {
        < 1 => throw new UsageException("--threads must be at least 1."),
        1 => new Bench(),
        _ => new Threaded(threads)
    };

    public sealed record Bench : SpeedWorkload
    {
        public override int Threads => 1;
    }

    public sealed record Threaded(int Threads) : SpeedWorkload
    {
        public override int Threads { get; } = Threads;
    }
}

internal abstract record SpeedRequest
{
    public const int DefaultRuns = 9;
    public const int DefaultProfileDepth = 12;

    private SpeedRequest(Target target) => Target = target;

    public Target Target { get; }

    public sealed record Compare : SpeedRequest
    {
        public Compare(SpeedWorkload workload, int runs, Target target) : base(target)
        {
            if (runs < 1)
                throw new UsageException("Runs must be at least 1.");

            Workload = workload;
            Runs = runs;
        }

        public SpeedWorkload Workload { get; }
        public int Runs { get; }

        public string Describe(int positions) => Workload switch
        {
            SpeedWorkload.Threaded threaded => string.Create(CultureInfo.InvariantCulture,
                $"{Runs} paired runs, {threaded.Threads} threads, Hash {BenchProcedures.ThreadedHashMegabytes}, {positions} bench positions at movetime {BenchProcedures.ThreadedMoveTimeMilliseconds}"),
            _ => string.Create(CultureInfo.InvariantCulture,
                $"{Runs} paired runs, 1 thread, bench over UCI ({BenchProcedures.WarmUpBenches} warm-up benches, then 1 timed)")
        };
    }

    public sealed record Profile : SpeedRequest
    {
        public Profile(int depth, Target target) : base(target)
        {
            if (depth < 1)
                throw new UsageException("The bench depth must be at least 1.");

            Depth = depth;
        }

        public int Depth { get; }

        public string Describe() => string.Create(CultureInfo.InvariantCulture, $"bench {Depth} from process start, EventPipe CPU sampling");
    }
}
