using System.Collections.Immutable;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Speed;

namespace Veloce.Runner.Spsa;

internal sealed record SpsaBatchOutput(ChildExit Exit, string StandardOutput, string StandardError, string Pgn);

internal abstract record BatchReading
{
    private BatchReading() { }

    public sealed record Played(BatchScore Score) : BatchReading;
    public sealed record Lost(string Reason) : BatchReading;
}

internal static class SpsaBatch
{
    public const string PlusName = "plus";
    public const string MinusName = "minus";
    public const string PgnFile = "games.pgn";
    public const int EngineThreads = 1;

    private const string MissingOption = "doesn't have option";

    public static ImmutableArray<string> Arguments(SpsaPlan plan, string enginePath, string bookPath, SpsaPerturbation perturbation,
        int pairs, int concurrency)
    {
        var args = new List<string>();
        AddEngine(PlusName, perturbation.Plus);
        AddEngine(MinusName, perturbation.Minus);
        args.AddRange(["-each", $"tc={plan.TimeControl}", "-rounds", Number(pairs), "-repeat", "-concurrency", Number(concurrency),
            .. TournamentWorker.OpeningArguments(plan.OpeningBook, bookPath),
            "-srand", Number(new SpsaDraw(plan.Seed, perturbation.Batch).OpeningSeed),
            .. TournamentWorker.AdjudicationArguments, "-pgnout", $"file={PgnFile}", "notation=san", "append=false", "min=false",
            "-autosaveinterval", "0", "-tournament", "roundrobin"]);
        return [.. args];

        void AddEngine(string name, ImmutableArray<int> values)
        {
            args.AddRange(["-engine", $"name={name}", $"cmd={enginePath}", "proto=uci",
                $"option.Hash={Number(plan.HashMegabytes)}", $"option.Threads={Number(EngineThreads)}"]);
            for (var i = 0; i < plan.Parameters.Length; i++)
                args.Add($"option.{plan.Parameters[i].Name}={Number(values[i])}");
        }
    }

    public static BatchReading Read(SpsaBatchOutput output, int pairs)
    {
        var text = output.StandardOutput + "\n" + output.StandardError;
        if (!MatchValidation.Succeeded(output.Exit))
            return new BatchReading.Lost($"fastchess ended with {BenchProcedures.Describe(output.Exit)}. {LastLine(output.StandardError) ?? LastLine(output.StandardOutput)}".TrimEnd());
        if (Lines(text).FirstOrDefault(line => line.Contains(MissingOption, StringComparison.Ordinal)) is { } missing)
            return new BatchReading.Lost($"the engine rejected a tuned option. {missing.Trim()}");

        var log = MatchEvidence.ValidateLog(new StringReader(text));
        if (!log.IsValid)
            return new BatchReading.Lost($"fastchess reported {log.WarningCount} illegal PV warning(s). {log.FirstWarning}");

        var pgn = MatchEvidence.ValidatePgn(new StringReader(output.Pgn));
        if (!pgn.BadGames.IsEmpty)
            return new BatchReading.Lost($"game {pgn.BadGames[0].Game} ended by {pgn.BadGames[0].Termination}");

        var counts = MatchEvidence.ParseCounts(new StringReader(output.StandardOutput), PlusName, MinusName);
        if (counts is null)
            return new BatchReading.Lost($"fastchess printed no 'Results of {PlusName} vs {MinusName}' summary");

        var games = 2 * pairs;
        if (counts.Games != games || pgn.GameCount != games || counts.Wins + counts.Losses + counts.Draws != games)
            return new BatchReading.Lost(string.Create(CultureInfo.InvariantCulture,
                $"fastchess reported {counts.Games} games (W {counts.Wins}, L {counts.Losses}, D {counts.Draws}) and saved {pgn.GameCount}, but the batch played {games}"));

        return new BatchReading.Played(new BatchScore(counts.Wins, counts.Losses, counts.Draws));
    }

    private static IEnumerable<string> Lines(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
            yield return line;
    }

    private static string? LastLine(string text) => Lines(text).LastOrDefault(line => !string.IsNullOrWhiteSpace(line))?.Trim();

    private static string Number<T>(T value) where T : IFormattable => value.ToString(null, CultureInfo.InvariantCulture);
}
