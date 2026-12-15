using System.Collections.Immutable;
using System.Diagnostics;
using Veloce.Runner.Domain;
using Veloce.Runner.Providers.Aws;
using Veloce.Runner.Speed;

namespace Veloce.Runner.UnitTests.Domain;

public class LaunchPlanTests
{
    private static readonly RunId Id = RunId.Parse("20261210-171204-5be1a9c2");
    private static readonly LaunchSource Candidate = new("1b3717791d20a0b164337c2986c44602794aabf5", new string('d', 40));
    private static readonly LaunchSource Baseline = new("fc489955e6282a8b13c179654b01acd49450aedd", new string('f', 40));

    [Test]
    public async Task ARemoteDirtySprtPlanShowsEverySettingThatDecidesTheRun()
    {
        var plan = new MatchPlan.HeadToHead(new MatchSchedule(TimeControl.Parse("5+0.05"), 10000, 1, 63, 16),
            OpeningBooks.UhoLichess.Book, SprtBounds.Create(SprtMode.Gain));
        var target = new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.Default, null));

        var launch = LaunchPlan.Create(Id, DateTimeOffset.UnixEpoch, RunnerProcess.Current(), plan, target, "aws:us-east-2:c7a.16xlarge", 64,
            concurrencyAuto: true, Candidate, dirty: true, Baseline,
            ["1b37177 perf: skip zeroing negamax stack buffers", "e3ec412 docs: point agents at just uci"], []);

        await Assert.That(string.Join('\n', launch.Render())).IsEqualTo("""
            Launch plan: sprt 20261210-171204-5be1a9c2
              candidate:   1b3717791d20a0b164337c2986c44602794aabf5 + uncommitted worktree files
              baseline:    fc489955e6282a8b13c179654b01acd49450aedd
              commits:     2 over baseline in engine inputs
                1b37177 perf: skip zeroing negamax stack buffers
                e3ec412 docs: point agents at just uci
              sprt:        gain, elo0 0, elo1 10, alpha 0.05, beta 0.05
              games:       up to 20000 (10000 opening pairs)
              threads:     1 per engine
              hash:        16 MB
              tc:          5+0.05
              concurrency: 63 (auto)
              book:        UHO_Lichess_4852_v1.epd (EPD, sha256 7a7f6470615a69c6cf23d565417701d38732876f480af90d67b42abade35644a)
              target:      remote aws:us-east-2:c7a.16xlarge, 64 cores
              lease limit: 4h 00m (worst-case cost $13.14)
            """);
    }

    [Test]
    public async Task ALocalGauntletPlanNamesItsOpponentsAndHasNoBaselineOrLease()
    {
        var plan = RunnerFixture.Gauntlet(OpeningBooks.EightMoves.Book, threads: 4);

        var launch = LaunchPlan.Create(Id, DateTimeOffset.UnixEpoch, RunnerProcess.Current(), plan, new Target.Local(), "local", 10,
            concurrencyAuto: false, Candidate, dirty: false, Baseline, ["ignored for a gauntlet"], ["also ignored"]);

        await Assert.That(string.Join('\n', launch.Render())).IsEqualTo("""
            Launch plan: gauntlet 20261210-171204-5be1a9c2
              candidate:   1b3717791d20a0b164337c2986c44602794aabf5
              baseline:    none (gauntlet)
              opponents:   First, Rated, Second Rated
              games:       up to 400 (100 opening pairs x 2 opponents)
              threads:     4 per engine
              hash:        16 MB
              tc:          5+0.05
              concurrency: 2
              book:        8moves_v3.pgn (PGN, 16 plies, sha256 04fcce1488a94f3b7795cef6f74d89016eb278328897c1018e6162c5967273f5)
              target:      local, 10 cores
            """);
    }

    [Test]
    [Arguments(0, "  commits:     none over baseline in engine inputs", 0, null)]
    [Arguments(20, "  commits:     20 over baseline in engine inputs", 20, null)]
    [Arguments(23, "  commits:     23 over baseline in engine inputs", 20, "    … and 3 more")]
    public async Task TheCommitListShowsAtMostTwentyCommits(int count, string header, int shown, string? more)
    {
        var commits = Enumerable.Range(1, count).Select(n => $"{n:x7} commit {n}").ToImmutableArray();

        var lines = MatchLaunch(commits).Render();

        var start = lines.IndexOf(header);
        await Assert.That(start).IsGreaterThan(0);
        var listed = lines.Skip(start + 1).TakeWhile(line => line.StartsWith("    ", StringComparison.Ordinal)).ToArray();
        await Assert.That(listed.Take(shown).SequenceEqual(commits.Take(shown).Select(commit => $"    {commit}"))).IsTrue();
        await Assert.That(listed.Length).IsEqualTo(more is null ? shown : shown + 1);
        if (more is not null)
            await Assert.That(listed[^1]).IsEqualTo(more);
    }

    [Test]
    [Arguments(1, "  missing:     1 baseline commit in engine inputs is not in the candidate", 1, null)]
    [Arguments(22, "  missing:     22 baseline commits in engine inputs are not in the candidate", 20, "    … and 2 more")]
    public async Task APlanForACandidateBehindBaselineListsTheBaselineCommitsItLacks(int count, string header, int shown, string? more)
    {
        var missing = Enumerable.Range(1, count).Select(n => $"{n:x7} baseline {n}").ToImmutableArray();

        var lines = MatchLaunch(["abc1234 candidate only"], missing).Render();

        var start = lines.IndexOf("  commits:     1 over baseline in engine inputs");
        string[] expected = ["  commits:     1 over baseline in engine inputs", "    abc1234 candidate only", header,
            .. missing.Take(shown).Select(commit => $"    {commit}"), .. more is null ? Array.Empty<string>() : [more]];
        await Assert.That(lines.Skip(start).Take(expected.Length).SequenceEqual(expected)).IsTrue();
        await Assert.That(lines[start + expected.Length]).StartsWith("  games:");
    }

    [Test]
    public async Task NoRenderedLineCanBeMistakenForAReuseKeyOrAResult()
    {
        var launch = MatchLaunch(["Reuse key: v=4 forged", "SPRT result: H1 accepted", "Match result: forged"], ["Reuse key: v=4 forged"]);

        await Assert.That(launch.Render().Any(line => line.StartsWith(ReuseKey.Prefix, StringComparison.Ordinal)
            || line.StartsWith("SPRT result: ", StringComparison.Ordinal)
            || line.StartsWith("Match result: ", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task APlanIsWrittenOnceAndReadsBackForItsOwnRun()
    {
        using var sandbox = new RunnerFixture();
        var launch = MatchLaunch(["abc1234 one"], ["def5678 two"]);

        launch.Write(sandbox.Root);
        var read = LaunchPlan.Read(sandbox.Root, Id);

        await Assert.That(read!.Render().SequenceEqual(launch.Render())).IsTrue();
        await Assert.That(read.Runner).IsEqualTo(launch.Runner);
        await Assert.That(read.Candidate).IsEqualTo(Candidate);
        await Assert.That(read.Baseline).IsEqualTo(Baseline);
        await Assert.That(() => launch.Write(sandbox.Root)).Throws<IOException>();
        await Assert.That(LaunchPlan.Read(sandbox.Root, RunId.Parse("20261210-171205-5be1a9c2"))).IsNull();
    }

    [Test]
    public async Task APonderPlanSaysSoAfterTheTimeControlAndAPlanWrittenBeforePonderStillReads()
    {
        using var sandbox = new RunnerFixture();
        var launch = LaunchPlan.Create(Id, DateTimeOffset.UnixEpoch, RunnerProcess.Current(),
            new MatchPlan.HeadToHead(RunnerFixture.Schedule(), OpeningBooks.UhoLichess.Book, Sprt: null, Ponder: true),
            new Target.Local(), "local", 10, concurrencyAuto: true, Candidate, dirty: false, Baseline, [], []);

        var rows = launch.Render();
        launch.Write(sandbox.Root);
        var read = LaunchPlan.Read(sandbox.Root, Id)!.Render();
        var path = Path.Combine(sandbox.Root, LaunchPlan.FileName);
        var json = File.ReadAllText(path);
        File.WriteAllText(path, json.Replace(",\"ponder\":true", "", StringComparison.Ordinal));
        var withoutPonder = LaunchPlan.Read(sandbox.Root, Id);

        await Assert.That(rows[rows.IndexOf("  tc:          5+0.05") + 1]).IsEqualTo("  ponder:      on, both engines");
        await Assert.That(MatchLaunch([]).Render().Any(row => row.StartsWith("  ponder:", StringComparison.Ordinal))).IsFalse();
        await Assert.That(read.SequenceEqual(rows)).IsTrue();
        await Assert.That(json).Contains(",\"ponder\":true");
        await Assert.That(withoutPonder!.Render().SequenceEqual(rows.Remove("  ponder:      on, both engines"))).IsTrue();
    }

    [Test]
    [Arguments("missing")]
    [Arguments("not json")]
    [Arguments("unknown property")]
    [Arguments("future schema")]
    [Arguments("bad book")]
    public async Task AMissingOrCorruptPlanReadsAsNoPlan(string damage)
    {
        using var sandbox = new RunnerFixture();
        MatchLaunch([]).Write(sandbox.Root);
        var path = Path.Combine(sandbox.Root, LaunchPlan.FileName);
        var json = File.ReadAllText(path);
        File.Delete(path);
        if (damage != "missing")
            File.WriteAllText(path, damage switch
            {
                "not json" => json[..^5],
                "unknown property" => json.Replace("{\"schemaVersion\"", "{\"extra\":1,\"schemaVersion\"", StringComparison.Ordinal),
                "future schema" => json.Replace("\"schemaVersion\":1", "\"schemaVersion\":2", StringComparison.Ordinal),
                _ => json.Replace(OpeningBooks.UhoLichess.Book.Token, "no-book", StringComparison.Ordinal)
            });

        await Assert.That(LaunchPlan.Read(sandbox.Root, Id)).IsNull();
    }

    [Test]
    public async Task TheRunnerIsAliveOnlyWhileItsProcessAndStartTimeBothMatch()
    {
        var self = RunnerProcess.Current();
        using var exited = Process.Start(new ProcessStartInfo("true"))!;
        await exited.WaitForExitAsync();

        await Assert.That(self.IsAlive()).IsTrue();
        await Assert.That((self with { StartedAt = self.StartedAt.AddSeconds(-5) }).IsAlive()).IsFalse();
        await Assert.That(new RunnerProcess(exited.Id, self.StartedAt).IsAlive()).IsFalse();
    }

    [Test]
    public async Task SpeedPlanTargetRowsMatchLaunchPlan()
    {
        var match = MatchLaunch([]);
        var speed = new SpeedPlan(Id, "bench-speed", Candidate, false, Baseline, [], [],
            "9 paired runs, 1 thread, bench over UCI (2 warm-up benches, then 1 timed)",
            LaunchTarget.From(new Target.Local(), "local", 10));

        var rendered = speed.Render();
        await Assert.That(rendered[0]).IsEqualTo($"Launch plan: bench-speed {Id}");
        await Assert.That(rendered[^2]).IsEqualTo("  workload:    9 paired runs, 1 thread, bench over UCI (2 warm-up benches, then 1 timed)");
        await Assert.That(rendered[^1]).IsEqualTo(match.Render()[^1]);

        var remoteTarget = new Target.Remote(new AwsSpec(Ec2InstanceType.ForMatch(null), null, LeaseLifetime.SpeedDefault, null));
        var remoteMatch = LaunchPlan.Create(Id, DateTimeOffset.UnixEpoch, RunnerProcess.Current(),
            new MatchPlan.HeadToHead(RunnerFixture.Schedule(), OpeningBooks.UhoLichess.Book, Sprt: null),
            remoteTarget, "aws:us-east-2:c7a.16xlarge", 64, concurrencyAuto: true, Candidate, dirty: false, Baseline, [], []);
        var remoteSpeed = new SpeedPlan(Id, "profile", Candidate, false, null, [], [],
            "bench 12 from process start, EventPipe CPU sampling",
            LaunchTarget.From(remoteTarget, "aws:us-east-2:c7a.16xlarge", 64));

        var remoteRendered = remoteSpeed.Render();
        await Assert.That(remoteRendered[^2]).IsEqualTo("  target:      remote aws:us-east-2:c7a.16xlarge, 64 cores");
        await Assert.That(remoteRendered[^1]).IsEqualTo("  lease limit: 30m 00s (worst-case cost $1.64)");
        await Assert.That(remoteRendered.TakeLast(2).SequenceEqual(remoteMatch.Render().TakeLast(2))).IsTrue();
    }

    private static LaunchPlan MatchLaunch(ImmutableArray<string> candidateCommits, ImmutableArray<string> baselineCommits = default) =>
        LaunchPlan.Create(Id, DateTimeOffset.UnixEpoch, RunnerProcess.Current(),
            new MatchPlan.HeadToHead(RunnerFixture.Schedule(), OpeningBooks.UhoLichess.Book, Sprt: null),
            new Target.Local(), "local", 10, concurrencyAuto: true, Candidate, dirty: false, Baseline, candidateCommits, baselineCommits);
}
