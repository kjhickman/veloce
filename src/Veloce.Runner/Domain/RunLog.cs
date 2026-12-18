using System.Globalization;
using System.Text.RegularExpressions;

namespace Veloce.Runner.Domain;

internal sealed record RunLogScan(int GamesFinished, int? GameCap, DateTimeOffset? GamesStartedAt,
    string? Elo, string? Llr, bool Leased, bool Terminated, string? Ending)
{
    public static RunLogScan Empty { get; } = new(0, null, null, null, null, false, false, null);

    public string? FailureDiagnostic => Ending is not null && RunLog.FailureLine().Match(Ending) is { Success: true } failure
        ? failure.Groups["diagnostic"].Value
        : null;
}

internal static partial class RunLog
{
    public const string RunnerPrefix = "[runner] ";
    public const string OutPrefix = "[out] ";
    public const string ErrPrefix = "[err] ";
    public const string StartedGame = "Started game ";

    private const string GamesStarted = "Games started at ";
    private const string FinishedGame = OutPrefix + "Finished game ";
    private const string EloLine = OutPrefix + "Elo: ";
    private const string LlrLine = OutPrefix + "LLR: ";
    private const string LeasedLine = OutPrefix + "Leased i-";
    private const string TerminatedLine = OutPrefix + "Terminated i-";
    private const string GamesStartedLine = RunnerPrefix + GamesStarted;

    public static string GamesStartedAt(DateTimeOffset at) => GamesStarted + at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static void WritePrefixed(TextWriter log, string prefix, string text)
    {
        using var lines = new StringReader(text);
        var line = lines.ReadLine();
        do
        {
            log.WriteLine(prefix + line);
        } while ((line = lines.ReadLine()) is not null);
    }

    public static RunLogScan Scan(IEnumerable<string> lines)
    {
        var finished = 0;
        int? cap = null;
        DateTimeOffset? startedAt = null;
        string? elo = null, llr = null, failure = null, last = null;
        bool leased = false, terminated = false;
        foreach (var line in lines)
        {
            last = line;
            if (line.StartsWith(FinishedGame, StringComparison.Ordinal))
                finished++;
            else if (cap is null && StartedGameLine().Match(line) is { Success: true } started)
                cap = int.TryParse(started.Groups["cap"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var total) ? total : null;
            else if (startedAt is null && line.StartsWith(GamesStartedLine, StringComparison.Ordinal))
                startedAt = DateTimeOffset.TryParseExact(line.AsSpan(GamesStartedLine.Length), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var at) ? at : null;
            else if (line.StartsWith(EloLine, StringComparison.Ordinal))
                elo = line[EloLine.Length..];
            else if (line.StartsWith(LlrLine, StringComparison.Ordinal))
                llr = line[LlrLine.Length..];
            else if (line.StartsWith(LeasedLine, StringComparison.Ordinal))
                leased = true;
            else if (line.StartsWith(TerminatedLine, StringComparison.Ordinal))
                terminated = true;

            if (FailureLine().IsMatch(line))
                failure = line;
            else if (failure is not null && !line.StartsWith(RunnerPrefix, StringComparison.Ordinal))
                failure = null;
        }

        var ending = last is not null && (last.StartsWith("SPRT result: ", StringComparison.Ordinal)
            || last.StartsWith("Match result: ", StringComparison.Ordinal)) ? last : failure;
        return new RunLogScan(finished, cap, startedAt, elo, llr, leased, terminated, ending);
    }

    [GeneratedRegex(@"\A\[out\] Started game [0-9]+ of (?<cap>[0-9]+)\b")]
    private static partial Regex StartedGameLine();

    [GeneratedRegex(@"\A\[runner\] (?:SPRT|Match|Gauntlet) failed: (?<diagnostic>.*)\z")]
    internal static partial Regex FailureLine();
}
