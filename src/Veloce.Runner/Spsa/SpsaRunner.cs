using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Speed;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Spsa;

internal abstract record SpsaRequest
{
    private SpsaRequest(Target target, int? concurrency)
    {
        Target = target;
        Concurrency = concurrency is > 0 ? concurrency : null;
    }

    public Target Target { get; }
    public int? Concurrency { get; }

    public sealed record Start : SpsaRequest
    {
        public Start(Target target, int? concurrency, SourcePolicy source, int games, int batchPairs, double learningRate, ulong? seed,
            ImmutableArray<string> only, ImmutableArray<KeyValuePair<string, int>> starts, TimeControl timeControl, int hashMegabytes,
            OpeningBook book) : base(target, concurrency)
        {
            RequireGames(games);
            if (batchPairs < 1)
                throw new UsageException("--batch-pairs must be at least 1.");
            if (!double.IsFinite(learningRate) || learningRate <= 0)
                throw new UsageException("--learning-rate must be positive.");
            if (hashMegabytes is < 1 or > MatchSchedule.MaxHashMegabytes)
                throw new UsageException($"Hash must be between 1 and {MatchSchedule.MaxHashMegabytes} MB.");

            Source = source;
            Games = games;
            BatchPairs = batchPairs;
            LearningRate = learningRate;
            Seed = seed;
            Only = only;
            Starts = starts;
            TimeControl = timeControl;
            HashMegabytes = hashMegabytes;
            Book = book;
        }

        public SourcePolicy Source { get; }
        public int Games { get; }
        public int BatchPairs { get; }
        public double LearningRate { get; }
        public ulong? Seed { get; }
        public ImmutableArray<string> Only { get; }
        public ImmutableArray<KeyValuePair<string, int>> Starts { get; }
        public TimeControl TimeControl { get; }
        public int HashMegabytes { get; }
        public OpeningBook Book { get; }
    }

    public sealed record Resume : SpsaRequest
    {
        public Resume(Target target, int? concurrency, RunId id, int? games) : base(target, concurrency)
        {
            if (games is { } cap)
                RequireGames(cap);

            Id = id;
            Games = games;
        }

        public RunId Id { get; }
        public int? Games { get; }
    }

    private static void RequireGames(int games)
    {
        if (games < 2 || games % 2 != 0)
            throw new UsageException("--games must be a positive even number, because every opening is played twice.");
    }
}

internal sealed class SpsaRunner(EngineSources sources, ExecutionHosts hosts, IRemoteProvider remote, OpeningBookStore books,
    IChildProcesses processes, TimeProvider time)
{
    public async Task<SpsaStop> RunAsync(SpsaRequest request, Action<RunLine> onLine, CancellationToken ct)
    {
        var repo = await sources.FindRepositoryAsync(Environment.CurrentDirectory, ct);
        var scratch = Directory.CreateTempSubdirectory("veloce-spsa-");
        try
        {
            return request switch
            {
                SpsaRequest.Start start => await StartAsync(start, repo, scratch.FullName, onLine, ct),
                SpsaRequest.Resume resume => await ResumeAsync(resume, repo, scratch.FullName, onLine, ct),
                _ => throw new ArgumentOutOfRangeException(nameof(request))
            };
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

    private async Task<SpsaStop> StartAsync(SpsaRequest.Start request, Repository repo, string scratch, Action<RunLine> onLine,
        CancellationToken ct)
    {
        var host = await ResolveHostAsync(request.Target, repo, request.Book, onLine, ct);
        var snapshots = await sources.CaptureAsync(repo, request.Source, withBaseline: false, scratch, ct);
        var localRid = ExecutionHosts.DetectRid();
        var build = new TuningBuild(localRid, await PublishTuningBuildAsync(snapshots, localRid, scratch, onLine, ct));
        ImmutableArray<SpsaParameter> declared;
        await using (var engine = processes.Converse(new ProcessStartInfo(build.Executable)))
            declared = await TuningBuildOptions.ReadAsync(engine, time, ct);

        var parameters = TuningBuildOptions.Select(declared, request.Only, request.Starts);
        var id = RunId.New();
        var plan = new SpsaPlan(SpsaPlan.CurrentSchemaVersion, id.Value, time.GetUtcNow(),
            new LaunchSource(snapshots.Candidate.ProvenanceCommit, snapshots.Candidate.TreeHash),
            await sources.HasUncommittedEngineInputsAsync(repo, ct), parameters, SpsaGains.Create(request.LearningRate, request.Games / 2),
            request.Seed ?? (ulong)Random.Shared.NextInt64(), request.BatchPairs, request.TimeControl.Value, request.HashMegabytes,
            request.Book.Token, MatchPlan.RulesVersion);
        var folder = SpsaRunFolder.Create(repo, id);
        folder.ImportSource(snapshots.Candidate.Root);
        folder.WritePlan(plan);
        return await RunSessionAsync(request, folder, plan, SpsaProgress.From(plan, []), request.Games / 2, host, build, scratch, onLine, ct);
    }

    private async Task<SpsaStop> ResumeAsync(SpsaRequest.Resume request, Repository repo, string scratch, Action<RunLine> onLine,
        CancellationToken ct)
    {
        var folder = SpsaRunFolder.Open(repo, request.Id);
        var plan = folder.ReadPlan()
            ?? throw new RunnerException($"SPSA tune '{request.Id}' has no readable plan.json, so it cannot be resumed. Start a new tune.");
        if (!Directory.Exists(folder.SourceRoot))
            throw new RunnerException($"SPSA tune '{request.Id}' has no source snapshot at '{folder.SourceRoot}', so it cannot be resumed.");

        var progress = SpsaProgress.From(plan, folder.ReadJournal());
        var pairCap = request.Games / 2 ?? folder.ReadSession()?.PairCap ?? plan.Gains.ScheduledPairs;
        if (progress.PairsApplied >= pairCap)
            throw new UsageException(string.Create(CultureInfo.InvariantCulture,
                $"SPSA tune '{request.Id}' has played {2 * progress.PairsApplied} games, so a cap of {2 * pairCap} leaves nothing to play. Pass a larger --games to extend it."));

        var host = await ResolveHostAsync(request.Target, repo, plan.OpeningBook, onLine, ct);
        return await RunSessionAsync(request, folder, plan, progress, pairCap, host, null, scratch, onLine, ct);
    }

    private async Task<SpsaStop> RunSessionAsync(SpsaRequest request, SpsaRunFolder folder, SpsaPlan plan, SpsaProgress progress, long pairCap,
        SpsaHost host, TuningBuild? build, string scratch, Action<RunLine> onLine, CancellationToken ct)
    {
        var concurrency = request.Concurrency ?? ConcurrencyPolicy.Compute(host.Profile.Cores, SpsaBatch.EngineThreads, ponder: false);
        var slots = SpsaMath.PartitionSlots(concurrency, pairCap, plan.BatchPairs);
        var target = LaunchTarget.From(request.Target, host.Profile.TargetKey, host.Profile.Cores);
        var resume = SpsaStatus.ResumeCommand(folder.Id, target);
        await using var writer = folder.BeginSession(RunnerProcess.Current(), time.GetUtcNow(), target, concurrency, request.Concurrency is null,
            pairCap, onLine);
        try
        {
            foreach (var line in plan.Render().Concat(writer.Session.Render(plan, progress)))
                writer.Diagnostic(line);
            writer.Diagnostic($"Results: {folder.Root}");

            if (build?.Rid != host.Profile.EngineRid)
            {
                var source = new SourceSnapshots(new EngineSnapshot(folder.SourceRoot, plan.Source.Commit, plan.Source.Tree), null);
                build = new TuningBuild(host.Profile.EngineRid,
                    await PublishTuningBuildAsync(source, host.Profile.EngineRid, Path.Combine(scratch, "session"), writer.Log, ct));
            }

            var end = await (host switch
            {
                SpsaHost.Local local => TuneAsync(new LocalSpsaMachine(processes, local.Fastchess, build.Executable, local.Book, scratch), ct),
                SpsaHost.Remote leased => leased.Lease.WithMachineAsync(folder.Id,
                    (machine, leaseCt) => RemoteEngineStaging.WithStagedEnginesAsync(processes, time, machine, folder.Id, build.Engines,
                        withBaseline: false, scratch, "SPSA tune",
                        stagedCt => TuneAsync(new SshSpsaMachine(processes, machine, folder.Id, plan.OpeningBook), stagedCt), leaseCt),
                    writer.Log, ct),
                _ => throw new ArgumentOutOfRangeException(nameof(host))
            });

            var games = Invariant($"{2 * end.Progress.PairsApplied} of {2 * pairCap} games");
            writer.End(time.GetUtcNow(), end.Stop);
            switch (end.Stop)
            {
                case SpsaStop.ReachedCap:
                    writer.Diagnostic($"SPSA finished: {games}. Tuned values:");
                    foreach (var value in SpsaStatus.Values(plan, end.Progress.Theta))
                        writer.Diagnostic($"  {value}");
                    break;
                case SpsaStop.LeaseEnding:
                    writer.Diagnostic($"SPSA stopped: the lease was ending after {games}. Continue with: {resume}");
                    break;
                default:
                    writer.Diagnostic($"SPSA stopped: canceled after {games}. Continue with: {resume}");
                    break;
            }

            return end.Stop;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            writer.End(time.GetUtcNow(), SpsaStop.Canceled);
            writer.Diagnostic($"SPSA stopped: canceled before this session played a batch. Continue with: {resume}");
            return SpsaStop.Canceled;
        }
        catch (Exception ex) when (ex is RunnerException or UsageException or IOException or UnauthorizedAccessException)
        {
            writer.End(time.GetUtcNow(), SpsaStop.Failed, ex.Message);
            writer.Log(new RunLine($"SPSA failed: {ex.Message}", true));
            writer.Log(new RunLine($"Continue with: {resume}", true));
            return SpsaStop.Failed;
        }

        async Task<SpsaLoopEnd> TuneAsync(ISpsaMachine machine, CancellationToken tuneCt)
        {
            await machine.RequireBookAsync(plan.OpeningBook, tuneCt);
            var compliance = await machine.CheckComplianceAsync(writer.Log, tuneCt);
            tuneCt.ThrowIfCancellationRequested();
            if (!MatchValidation.Succeeded(compliance))
                throw new RunnerException($"fastchess --compliance failed for the tuning build ({BenchProcedures.Describe(compliance)}).");

            await using (var engine = machine.StartEngine())
                TuningBuildOptions.Require(await TuningBuildOptions.ReadAsync(engine, time, tuneCt), plan.Parameters);

            return await new SpsaLoop(time).RunAsync(plan, progress, pairCap, slots, machine, writer, tuneCt);
        }
    }

    private async Task<SpsaHost> ResolveHostAsync(Target target, Repository repo, OpeningBook book, Action<RunLine> onLine, CancellationToken ct)
    {
        if (target is Target.Remote leased)
            return new SpsaHost.Remote(remote.ResolveMachine(leased.Spec, repo, book));

        var rid = ExecutionHosts.DetectRid();
        var fastchess = ExecutionHosts.FindOnPath("fastchess") ?? ExecutionHosts.FindOnPath("fast-chess")
            ?? throw new RunnerException("fastchess was not found on PATH.");
        return new SpsaHost.Local(new ExecutionProfile(rid, await hosts.DetectCoresAsync(ct), "local", rid), fastchess,
            await books.LocalPathAsync(repo, book, onLine, ct));
    }

    private async Task<string> PublishTuningBuildAsync(SourceSnapshots source, string rid, string scratch, Action<RunLine> onLine,
        CancellationToken ct) =>
        await sources.PublishAsync(source, EngineBuild.Tuning, rid, Path.Combine(scratch, rid), onLine, ct);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private abstract record SpsaHost(ExecutionProfile Profile)
    {
        public sealed record Local(ExecutionProfile Profile, string Fastchess, string Book) : SpsaHost(Profile);
        public sealed record Remote(IMachineLease Lease) : SpsaHost(Lease.Profile);
    }

    private sealed record TuningBuild(string Rid, string Engines)
    {
        public string Executable => Path.Combine(Engines, "candidate", EngineSources.ExecutableName("Veloce.Uci", Rid));
    }
}
