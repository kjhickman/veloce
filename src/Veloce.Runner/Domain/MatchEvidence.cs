using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Veloce.Runner.Domain;

internal enum FinishReason { SprtH0, SprtH1, Completed, Interrupted, Error }

internal sealed record EventSummary(int StartedConcurrency, FinishReason Finish);

internal sealed record EvidenceFiles(string Root)
{
    public string Pgn => Path.Combine(Root, "games.pgn");
    public string Events => Path.Combine(Root, "events.ndjson");
    public string FastchessLog => Path.Combine(Root, "fastchess.log");
    public string RunLog => Path.Combine(Root, "run.log");
    public string Config => Path.Combine(Root, "config.json");
    public string Anchors => Path.Combine(Root, "anchors.csv");
    public string RatingsCsv => Path.Combine(Root, "ratings.csv");
    public string RatingsText => Path.Combine(Root, "ratings.txt");
    public string Status => Path.Combine(Root, "status.json");
}

internal sealed record BadGameTermination(int Game, string Round, string White, string Black, string Termination);

internal sealed record PgnValidationResult(int GameCount, ImmutableArray<BadGameTermination> BadGames)
{
    public bool IsValid => GameCount > 0 && BadGames.IsEmpty;
}

internal sealed record LogValidationResult(int WarningCount, string? FirstWarning)
{
    public bool IsValid => WarningCount == 0;
}

internal static partial class MatchEvidence
{
    public static PgnValidationResult ValidatePgn(TextReader reader, bool rejectTimeForfeits = true) =>
        Read(reader, new PgnScan(rejectTimeForfeits));

    public static Task<PgnValidationResult> ValidatePgnFileAsync(string path, CancellationToken ct, bool rejectTimeForfeits = true) =>
        ReadFileAsync(path, new PgnScan(rejectTimeForfeits), ct);

    public static LogValidationResult ValidateLog(TextReader reader, string? requiredEngine = null) => Read(reader, new LogScan(requiredEngine));

    public static Task<LogValidationResult> ValidateLogFileAsync(string path, CancellationToken ct, string? requiredEngine = null) =>
        ReadFileAsync(path, new LogScan(requiredEngine), ct);

    public static EventSummary ParseEvents(TextReader reader) => Read(reader, new EventScan());

    public static Task<EventSummary> ParseEventsFileAsync(string path, CancellationToken ct) =>
        ReadFileAsync(path, new EventScan(), ct);

    private interface IScan<TResult>
    {
        void ReadLine(string line);
        TResult Finish();
    }

    private static TResult Read<TResult>(TextReader reader, IScan<TResult> scan)
    {
        while (reader.ReadLine() is { } line)
            scan.ReadLine(line);

        return scan.Finish();
    }

    private static async Task<TResult> ReadFileAsync<TResult>(string path, IScan<TResult> scan, CancellationToken ct)
    {
        try
        {
            await foreach (var line in File.ReadLinesAsync(path, ct))
                scan.ReadLine(line);

            return scan.Finish();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RunnerException($"Cannot read match evidence '{path}': {ex.Message}", ex);
        }
    }

    private sealed class PgnScan(bool rejectTimeForfeits) : IScan<PgnValidationResult>
    {
        private readonly ImmutableArray<BadGameTermination>.Builder badGames = ImmutableArray.CreateBuilder<BadGameTermination>();
        private int gameCount;
        private string round = "";
        private string white = "";
        private string black = "";
        private string termination = "";

        public void ReadLine(string line)
        {
            if (line.StartsWith("[Event ", StringComparison.Ordinal))
            {
                AddBadGame();
                gameCount++;
                round = white = black = termination = "";
            }
            else if (gameCount > 0 && PgnTag().Match(line) is { Success: true } match)
            {
                var value = match.Groups[2].Value;
                switch (match.Groups[1].Value.ToUpperInvariant())
                {
                    case "ROUND": round = value; break;
                    case "WHITE": white = value; break;
                    case "BLACK": black = value; break;
                    case "TERMINATION": termination = value; break;
                }
            }
        }

        public PgnValidationResult Finish()
        {
            AddBadGame();
            return new PgnValidationResult(gameCount, badGames.ToImmutable());
        }

        private void AddBadGame()
        {
            if (UnplayableTermination().IsMatch(termination) || (rejectTimeForfeits && TimeForfeit().IsMatch(termination)))
                badGames.Add(new BadGameTermination(gameCount, round, white, black, termination));
        }
    }

    private sealed class LogScan(string? requiredEngine) : IScan<LogValidationResult>
    {
        private readonly string? engineSuffix = requiredEngine is null ? null : $" from {requiredEngine}";
        private int warningCount;
        private string? firstWarning;

        public void ReadLine(string line)
        {
            if (!line.StartsWith("Warning; Illegal PV move", StringComparison.Ordinal))
                return;
            if (engineSuffix is not null && line.Contains(" from ", StringComparison.Ordinal)
                && !line.EndsWith(engineSuffix, StringComparison.Ordinal))
                return;

            warningCount++;
            firstWarning ??= line;
        }

        public LogValidationResult Finish() => new(warningCount, firstWarning);
    }

    private sealed class EventScan : IScan<EventSummary>
    {
        private int lineNumber;
        private int? concurrency;
        private FinishReason? reason;

        public void ReadLine(string line)
        {
            lineNumber++;
            try
            {
                using var document = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new RunnerException($"Expected a fastchess event object at line {lineNumber}.");
                if (!root.TryGetProperty("event", out var kind) || kind.ValueKind != JsonValueKind.String)
                    return;
                if (kind.ValueEquals("tournament_started"))
                {
                    if (concurrency is not null)
                        throw new RunnerException("Fastchess events contain more than one tournament_started event.");
                    if (!root.TryGetProperty("concurrency", out var started) || started.ValueKind != JsonValueKind.Number
                        || !started.TryGetInt32(out var count) || count < 1)
                        throw new RunnerException($"Invalid or missing tournament_started concurrency at line {lineNumber}.");

                    concurrency = count;
                    return;
                }

                if (!kind.ValueEquals("tournament_finished"))
                    return;
                if (reason is not null)
                    throw new RunnerException("Fastchess events contain more than one tournament_finished event.");

                reason = (root.TryGetProperty("reason", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null) switch
                {
                    "sprt_h0" => FinishReason.SprtH0,
                    "sprt_h1" => FinishReason.SprtH1,
                    "completed" => FinishReason.Completed,
                    "interrupted" => FinishReason.Interrupted,
                    "error" => FinishReason.Error,
                    _ => throw new RunnerException($"Unknown or missing tournament_finished reason at line {lineNumber}.")
                };
            }
            catch (JsonException ex)
            {
                throw new RunnerException($"Invalid fastchess event JSON at line {lineNumber}: {ex.Message}", ex);
            }
        }

        public EventSummary Finish() => new(
            concurrency ?? throw new RunnerException("Fastchess events contain no tournament_started event."),
            reason ?? throw new RunnerException("Fastchess events contain no tournament_finished event."));
    }

    [GeneratedRegex("""\A\[(Round|White|Black|Termination) "(.*)"\]\z""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PgnTag();

    [GeneratedRegex("illegal move|abandoned|stall|disconnect", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnplayableTermination();

    [GeneratedRegex("time forfeit", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimeForfeit();
}
