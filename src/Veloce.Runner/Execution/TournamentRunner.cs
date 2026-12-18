using Veloce.Runner.Domain;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Execution;

internal sealed class TournamentRunner(EngineSources sources, ExecutionHosts hosts, ResultStore results, TimeProvider time)
{
    public async Task<RunOutcome> RunAsync(RunRequest request, Action<RunLine> onLine, CancellationToken ct)
    {
        var repo = await sources.FindRepositoryAsync(Environment.CurrentDirectory, ct);
        var scratch = Directory.CreateTempSubdirectory("veloce-runner-");
        try
        {
            var snapshots = await sources.CaptureAsync(repo, request.Source, withBaseline: request is RunRequest.HeadToHead, scratch.FullName, ct);
            OpponentRoster? opponents = null;
            if (request is RunRequest.Gauntlet gauntlet)
            {
                var selection = gauntlet.Roster;
                if (request.Target is Target.Remote && selection.LocalOpponentsDirectory is not null)
                    throw new UsageException("--opponents-dir cannot be used with --remote.");

                var path = selection.File ?? Path.Combine(repo.Root, "tools", "runner", "engines.json");
                opponents = (await OpponentRoster.LoadAsync(path, ct)).Select(selection, request.Play.EngineThreads);
            }

            var host = await hosts.ResolveAsync(request, repo, opponents, onLine, ct);
            var profile = host.Profile;
            var play = request.Play;
            var ponder = request is RunRequest.HeadToHead { Ponder: true };
            if (play.Concurrency is { } explicitConcurrency
                && (long)explicitConcurrency * ConcurrencyPolicy.CoresPerGame(play.EngineThreads, ponder) > profile.Cores)
                throw new UsageException($"Concurrency {explicitConcurrency} with {play.EngineThreads} engine threads{(ponder ? " and pondering" : "")} exceeds {profile.Cores} host cores.");

            var schedule = new MatchSchedule(play.TimeControl, play.Rounds, play.EngineThreads,
                play.Concurrency ?? ConcurrencyPolicy.Compute(profile.Cores, play.EngineThreads, ponder), play.HashMegabytes);
            MatchPlan plan;
            ReuseKey? key = null;
            if (request is RunRequest.HeadToHead headToHead)
            {
                plan = new MatchPlan.HeadToHead(schedule, request.Book, headToHead.Sprt?.Bounds, ponder);
                if (headToHead.Sprt is { } sprt)
                {
                    key = new ReuseKey(snapshots.Candidate.TreeHash, snapshots.Baseline!.TreeHash, sprt.Bounds, schedule,
                        request.Book, profile.TargetKey, profile.RuntimeKey, ponder);
                    if (sprt.Reuse && await results.FindReusableAsync(repo, key, ct) is { } hit)
                    {
                        ct.ThrowIfCancellationRequested();
                        onLine(new RunLine($"Reusing SPRT result in '{hit.Outcome.ResultDirectory}'.", false));
                        onLine(new RunLine(hit.Key.Format(), false));
                        foreach (var line in hit.SummaryLines)
                            onLine(new RunLine(line, false));
                        onLine(new RunLine(hit.DecisionLine, false));
                        return hit.Outcome;
                    }
                }
            }
            else
            {
                var selection = ((RunRequest.Gauntlet)request).Roster;
                plan = new MatchPlan.Gauntlet(schedule, request.Book, opponents!, selection.AnchorMode, selection.Simulations);
            }

            var id = RunId.New();
            var baseline = snapshots.Baseline is { } snapshot ? Source(snapshot) : null;
            var candidateCommit = snapshots.Candidate.ProvenanceCommit;
            var candidateCommits = baseline is null ? [] : await sources.EngineCommitsAsync(repo, baseline.Commit, candidateCommit, ct);
            var baselineCommits = baseline is null ? [] : await sources.EngineCommitsAsync(repo, candidateCommit, baseline.Commit, ct);
            var launch = LaunchPlan.Create(id, time.GetUtcNow(), RunnerProcess.Current(), plan, request.Target, profile.TargetKey,
                profile.Cores, concurrencyAuto: play.Concurrency is null, Source(snapshots.Candidate), request.Source == SourcePolicy.Dirty,
                baseline, candidateCommits, baselineCommits);
            await using var run = results.Begin(repo, launch, plan, key);
            foreach (var line in launch.Render())
                onLine(new RunLine(line, false));
            var location = $"Results: {run.Files.Root}";
            run.AppendDiagnostic(location);
            onLine(new RunLine(location, false));
            ExecutionEvidence evidence;
            try
            {
                var job = new PreparedJob(id, plan, await sources.PublishAsync(snapshots, EngineBuild.Standard, profile.EngineRid, scratch.FullName, Forward, ct));
                evidence = await host.ExecuteAsync(job, run.Files, Forward, ct);
            }
            catch (Exception ex) when (ex is RunnerException or IOException or UnauthorizedAccessException)
            {
                return await run.FailAsync(ex.Message, ct);
            }

            return await run.FinalizeAsync(evidence, ct);

            void Forward(RunLine line)
            {
                run.Append(line);
                onLine(line);
            }

            static LaunchSource Source(EngineSnapshot snapshot) => new(snapshot.ProvenanceCommit, snapshot.TreeHash);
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
}
