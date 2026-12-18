using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Spsa;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Spsa;

internal static class SpsaFixture
{
    public static readonly RunId Id = RunId.Parse("20261218-101500-1a2b3c4d");
    public static readonly DateTimeOffset PlannedAt = new(2026, 12, 18, 10, 15, 0, TimeSpan.Zero);
    public static readonly SpsaParameter Margin = new("Tune_ReverseFutilityMargin", 80, 30, 330, 80);
    public static readonly SpsaParameter Depth = new("Tune_QuietMovePruningMaxDepth", 3, 1, 6, 3);
    public static readonly LaunchTarget LocalTarget = new("local", 8, null, null);
    public static readonly LaunchTarget RemoteTarget = new("aws:us-east-2:c7a.16xlarge", 64, 18_000, 16.43m);

    public static SpsaPlan Plan(int games = 64, int batchPairs = 8, params SpsaParameter[] parameters) => new(
        SpsaPlan.CurrentSchemaVersion, Id.Value, PlannedAt, new LaunchSource(new string('c', 40), new string('d', 40)), Dirty: false,
        parameters.Length == 0 ? [Margin, Depth] : [.. parameters], SpsaGains.Create(0.002, games / 2), Seed: 8127346501, batchPairs,
        "5+0.05", 16, OpeningBooks.UhoLichess.Book.Token, MatchPlan.RulesVersion);

    public static Repository Repo(RunnerFixture sandbox) => new(sandbox.Root, sandbox.Root);

    public static SpsaRunFolder Folder(RunnerFixture sandbox) => SpsaRunFolder.Create(Repo(sandbox), Id);

    public static async Task<RunnerProcess> ExitedRunnerAsync()
    {
        using var process = Process.Start(new ProcessStartInfo("true"))!;
        await process.WaitForExitAsync();
        return new RunnerProcess(process.Id, PlannedAt);
    }

    public static SpsaSessionWriter Begin(SpsaRunFolder folder, RunnerProcess runner, long pairCap = 32, int concurrency = 7,
        LaunchTarget? target = null, DateTimeOffset? now = null, List<string>? lines = null) =>
        folder.BeginSession(runner, now ?? PlannedAt, target ?? LocalTarget, concurrency, concurrencyAuto: true, pairCap,
            line => lines?.Add(line.Text));

    public static SpsaJournalEntry Entry(long batch, long pairsApplied, long nextBatch, double margin, int session = 1,
        DateTimeOffset? at = null, int wins = 5, int losses = 4) => new(session, at ?? PlannedAt.AddSeconds(30 * (batch + 1)),
        new SpsaBatchRecord(batch, pairsApplied - 7, 8, 1, [1, -1], [95, 3], [65, 4], new BatchScore(wins, losses, 16 - wins - losses), 28.5),
        pairsApplied, nextBatch, new BatchScore(wins, losses, 16 - wins - losses), [margin, 3.25]);

    public static SpsaBatchOutput Played(int wins, int losses, int draws, string termination = "normal", int? savedGames = null,
        int? reportedGames = null, string extraOutput = "", int exitCode = 0)
    {
        var games = wins + losses + draws;
        var output = string.Create(CultureInfo.InvariantCulture, $"""
            Indexing opening suite...
            Started game 1 of {games} (plus vs minus)
            {extraOutput}
            Finished game 1 (plus vs minus): 1/2-1/2 {"{Draw by 3-fold repetition}"}
            --------------------------------------------------
            Results of plus vs minus (5+0.05, 1t, 16MB, UHO_Lichess_4852_v1.epd):
            Elo: -inf +/- nan, nElo: -inf +/- nan
            LOS: 0.00 %, DrawRatio: 0.00 %, PairsRatio: 0.00
            Games: 2, Wins: 0, Losses: 2, Draws: 0, Points: 0.0 (0.00 %)
            Ptnml(0-2): [1, 0, 0, 0, 0], WL/DD Ratio: inf
            --------------------------------------------------
            Finished game {games} (minus vs plus): 1-0 {"{White mates}"}
            --------------------------------------------------
            Results of plus vs minus (5+0.05, 1t, 16MB, UHO_Lichess_4852_v1.epd):
            Elo: 21.75 +/- 130.19, nElo: 30.25 +/- 170.24
            LOS: 62.94 %, DrawRatio: 37.50 %, PairsRatio: 1.50
            Games: {reportedGames ?? games}, Wins: {wins}, Losses: {losses}, Draws: {draws}, Points: {wins + draws / 2.0:0.0} (53.13 %)
            Ptnml(0-2): [0, 2, 3, 2, 1], WL/DD Ratio: 0.50
            --------------------------------------------------
            Finished match
            """);
        var pgn = string.Concat(Enumerable.Range(1, savedGames ?? games).Select(game => string.Create(CultureInfo.InvariantCulture, $"""
            [Event "Fastchess Tournament"]
            [Round "{(game + 1) / 2}"]
            [White "{(game % 2 == 1 ? "plus" : "minus")}"]
            [Black "{(game % 2 == 1 ? "minus" : "plus")}"]
            [Result "1/2-1/2"]
            [Termination "{(game == 2 ? termination : "normal")}"]

            1. e4 e5 1/2-1/2


            """)));
        return new SpsaBatchOutput(new ChildExit(exitCode, null, false), output, "", pgn);
    }

    public static ImmutableArray<string> OptionsOf(ImmutableArray<string> arguments, string engine)
    {
        var start = arguments.IndexOf($"name={engine}");
        return [.. arguments.Skip(start).TakeWhile(argument => argument is not ("-engine" or "-each"))
            .Where(argument => argument.StartsWith("option.", StringComparison.Ordinal))];
    }
}
