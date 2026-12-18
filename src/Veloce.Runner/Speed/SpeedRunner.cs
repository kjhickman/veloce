using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Speed;

internal sealed class SpeedRunner(EngineSources sources, ExecutionHosts hosts, IRemoteProvider remote, IChildProcesses processes, TimeProvider time)
{
    public const string DotnetTrace = "dotnet-trace@10.0.750501";
    private const int ReportedMethods = 25;
    private const string NotReported = "not reported";

    public async Task RunAsync(SpeedRequest request, Action<RunLine> onLine, CancellationToken ct)
    {
        var repo = await sources.FindRepositoryAsync(Environment.CurrentDirectory, ct);
        SpeedHost host = await request.Target.Match<Task<SpeedHost>>(
            local: async _ => new SpeedHost.Local(await LocalProfileAsync(ct)),
            remote: target => Task.FromResult<SpeedHost>(new SpeedHost.Remote(remote.ResolveMachine(target.Spec, repo))));
        var scratch = Directory.CreateTempSubdirectory("veloce-speed-");
        try
        {
            var snapshots = await sources.CaptureAsync(repo, SourcePolicy.Dirty, withBaseline: request is SpeedRequest.Compare, scratch.FullName, ct);
            var fens = request is SpeedRequest.Compare { Workload: SpeedWorkload.Threaded }
                ? BenchProcedures.ReadBenchPositions(snapshots.Candidate.Root) : [];
            var plan = await PlanAsync(request, repo, snapshots, host.Profile, fens.Length, ct);
            foreach (var line in plan.Render())
                Print(onLine, line);

            var engines = await sources.PublishAsync(snapshots, EngineBuild.Standard, host.Profile.EngineRid, scratch.FullName, onLine, ct);
            var trace = await ExecuteOnHostAsync(host, plan.Id, engines, scratch.FullName, request, repo, fens, onLine, ct);
            if (trace is not null)
                await ReportAsync(trace, onLine, ct);
        }
        finally
        {
            try
            {
                scratch.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onLine(new RunLine($"Cannot remove scratch directory '{scratch.FullName}': {ex.Message}", true));
            }
        }
    }

    private Task<string?> ExecuteOnHostAsync(SpeedHost host, RunId id, string engines, string scratch, SpeedRequest request,
        Repository repo, ImmutableArray<string> fens, Action<RunLine> onLine, CancellationToken ct)
    {
        return host switch
        {
            SpeedHost.Local => RunOnMachineAsync(new LocalBenchMachine(processes, engines, scratch, host.Profile.EngineRid), ct),
            SpeedHost.Remote remoteHost => remoteHost.Lease.WithMachineAsync(id,
                (machine, leaseCt) => SshBenchMachine.RunAsync(processes, time, machine, id, engines, request is SpeedRequest.Compare,
                    scratch, RunOnMachineAsync, leaseCt),
                onLine, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(host))
        };

        async Task<string?> RunOnMachineAsync(IBenchMachine machine, CancellationToken runCt)
        {
            switch (request)
            {
                case SpeedRequest.Compare compare:
                    await CompareAsync(machine, compare, fens, onLine, runCt);
                    return null;
                case SpeedRequest.Profile profiled:
                    return await ProfileAsync(machine, profiled, Path.Combine(repo.Root, "artifacts", "profiles"), onLine, runCt);
                default:
                    throw new ArgumentOutOfRangeException(nameof(request));
            }
        }
    }

    private abstract record SpeedHost(ExecutionProfile Profile)
    {
        public sealed record Local(ExecutionProfile Profile) : SpeedHost(Profile);
        public sealed record Remote(IMachineLease Lease) : SpeedHost(Lease.Profile);
    }

    private async Task<ExecutionProfile> LocalProfileAsync(CancellationToken ct)
    {
        var rid = ExecutionHosts.DetectRid();
        return new ExecutionProfile(rid, await hosts.DetectCoresAsync(ct), "local", rid);
    }

    private async Task<SpeedPlan> PlanAsync(SpeedRequest request, Repository repo, SourceSnapshots snapshots, ExecutionProfile profile,
        int positions, CancellationToken ct)
    {
        var candidate = Source(snapshots.Candidate);
        var baseline = snapshots.Baseline is { } snapshot ? Source(snapshot) : null;
        var candidateCommits = baseline is null ? [] : await sources.EngineCommitsAsync(repo, baseline.Commit, candidate.Commit, ct);
        var baselineCommits = baseline is null ? [] : await sources.EngineCommitsAsync(repo, candidate.Commit, baseline.Commit, ct);
        var (kind, workload) = request switch
        {
            SpeedRequest.Compare compare => ("bench-speed", compare.Describe(positions)),
            SpeedRequest.Profile profiled => ("profile", profiled.Describe()),
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };
        return new SpeedPlan(RunId.New(), kind, candidate, await sources.HasUncommittedEngineInputsAsync(repo, ct), baseline,
            candidateCommits, baselineCommits, workload, LaunchTarget.From(request.Target, profile.TargetKey, profile.Cores));

        static LaunchSource Source(EngineSnapshot snapshot) => new(snapshot.ProvenanceCommit, snapshot.TreeHash);
    }

    internal static async Task<SpeedJudgement?> CompareAsync(IBenchMachine machine, SpeedRequest.Compare request, ImmutableArray<string> fens,
        Action<RunLine> onLine, CancellationToken ct)
    {
        var candidateKernel = await ProbeKernelAsync(EngineSide.Candidate);
        var baselineKernel = await ProbeKernelAsync(EngineSide.Baseline);
        Print(onLine, $"machine: {machine.Name}, NNUE kernel {candidateKernel ?? NotReported} (candidate), {baselineKernel ?? NotReported} (baseline)");
        var start = await ReportLoadAsync(machine, "start", onLine, ct);
        var workload = request.Workload;
        if (workload is SpeedWorkload.Threaded threaded)
            Print(onLine, Invariant($"{threaded.Threads} threads, Hash {BenchProcedures.ThreadedHashMegabytes}, {fens.Length} bench positions at movetime {BenchProcedures.ThreadedMoveTimeMilliseconds}. Nodes vary between runs, so only nps is compared."));

        long? fingerprint = null;
        var pairs = ImmutableArray.CreateBuilder<SpeedPair>(request.Runs);
        for (var run = 1; run <= request.Runs; run++)
        {
            if (await MeasureAsync(run, EngineSide.Candidate) is not { } candidate || await MeasureAsync(run, EngineSide.Baseline) is not { } baseline)
                return null;

            pairs.Add(new SpeedPair(candidate, baseline));
        }

        if (workload is SpeedWorkload.Bench)
            Print(onLine, Invariant($"nodes: {fingerprint} on every run"));

        var judgement = PairedSpeedRule.Judge(pairs.MoveToImmutable());
        foreach (var line in PairedSpeedRule.Report(judgement))
            Print(onLine, line);

        var end = await ReportLoadAsync(machine, "end", onLine, ct);
        if ((start ?? end) is { } load && (start?.OneMinute >= load.LogicalCores / 4.0 || end?.OneMinute - workload.Threads >= load.LogicalCores / 4.0))
            Print(onLine, Invariant($"warning: other load reached a quarter of the {load.LogicalCores} logical cores and can skew nps. Rerun an inconclusive or small result on an idle machine."));

        return judgement;

        async Task<string?> ProbeKernelAsync(EngineSide side)
        {
            await using var probe = machine.Start(side, BenchProcedures.KernelProbeArguments);
            return await BenchProcedures.ReadKernelAsync(probe, null, ct);
        }

        async Task<long?> MeasureAsync(int run, EngineSide side)
        {
            BenchSample sample;
            await using (var engine = machine.Start(side, []))
            {
                sample = workload is SpeedWorkload.Threaded threads
                    ? await BenchProcedures.ThreadedAsync(engine, threads.Threads, fens, ct)
                    : await BenchProcedures.TimedBenchAsync(engine, ct);
            }

            Print(onLine, Invariant($"run {run} {side.Directory()}: {sample.Nodes} nodes {sample.Nps} nps"));
            if (workload is SpeedWorkload.Bench && (fingerprint ??= sample.Nodes) != sample.Nodes)
            {
                Print(onLine, "bench changed: nps comparison is not valid, run SPRT");
                return null;
            }

            return sample.Nps;
        }
    }

    internal async Task<string> ProfileAsync(IBenchMachine machine, SpeedRequest.Profile request, string profiles, Action<RunLine> onLine,
        CancellationToken ct)
    {
        var work = machine.WorkPath("profile.nettrace");
        string? kernel;
        await using (var engine = machine.Start(EngineSide.Candidate, ["bench", request.Depth.ToString(CultureInfo.InvariantCulture)],
            BenchProcedures.EventPipeEnvironment(work)))
        {
            kernel = await BenchProcedures.ReadKernelAsync(engine, onLine, ct);
        }

        Print(onLine, $"machine: {machine.Name}, NNUE kernel {kernel ?? NotReported}");
        Directory.CreateDirectory(profiles);
        var destination = Path.Combine(profiles,
            string.Create(CultureInfo.InvariantCulture, $"{time.GetLocalNow():yyyyMMdd-HHmmss}-{machine.Label}-{kernel ?? "unknown-kernel"}.nettrace"));
        await machine.FetchAsync(work, destination, ct);
        return destination;
    }

    private async Task ReportAsync(string trace, Action<RunLine> onLine, CancellationToken ct)
    {
        var exit = await processes.StreamAsync(new ProcessStartInfo("dotnet",
            ["tool", "exec", DotnetTrace, "--yes", "--", "report", trace, "topN", "-n", ReportedMethods.ToString(CultureInfo.InvariantCulture)]), onLine, ct);
        ct.ThrowIfCancellationRequested();
        if (!MatchValidation.Succeeded(exit))
            throw new RunnerException($"dotnet-trace report ended with {BenchProcedures.Describe(exit)}. The trace is at '{trace}'.");

        Print(onLine, $"trace: {trace}");
    }

    private static async Task<MachineLoad?> ReportLoadAsync(IBenchMachine machine, string when, Action<RunLine> onLine, CancellationToken ct)
    {
        var load = await machine.ReadLoadAsync(ct);
        if (load is { } value)
            Print(onLine, Invariant($"load average at {when}: {value.OneMinute:0.00} (1 minute), {value.LogicalCores} logical cores"));

        return load;
    }

    private static void Print(Action<RunLine> onLine, string text) => onLine(new RunLine(text, false));

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
