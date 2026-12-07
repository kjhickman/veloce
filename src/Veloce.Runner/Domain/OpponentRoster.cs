using System.Collections.Immutable;
using System.Text.Json;

namespace Veloce.Runner.Domain;

internal sealed record RatedOpponent(
    string Id,
    string PgnName,
    decimal Rating,
    decimal? Uncertainty,
    bool SupportsThreads,
    bool SupportsHash,
    ImmutableSortedDictionary<string, string> UciOptions,
    string SourceRepo,
    string SourceTag,
    string SourceCommit,
    string License,
    bool Enabled)
{
    public string ReleaseIdentity => $"{SourceRepo}@{SourceCommit}";
}

internal sealed class OpponentRoster
{
    public const string CandidateName = "Veloce";

    internal OpponentRoster(string ccrlList, string ccrlSnapshot, ImmutableArray<RatedOpponent> engines)
    {
        CcrlList = ccrlList;
        CcrlSnapshot = ccrlSnapshot;
        Engines = engines;
    }

    public int SchemaVersion => 1;
    public string CcrlList { get; }
    public string CcrlSnapshot { get; }
    public ImmutableArray<RatedOpponent> Engines { get; }

    public static async Task<OpponentRoster> LoadAsync(string path, CancellationToken ct)
    {
        try
        {
            return ParseJson(await File.ReadAllTextAsync(path, ct));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UsageException)
        {
            throw new UsageException($"Cannot load opponent roster '{path}': {ex.Message}", ex);
        }
    }

    public static OpponentRoster ParseJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (!root.GetProperty("schemaVersion").TryGetInt32(out var schemaVersion) || schemaVersion != 1)
                throw new UsageException("Opponent roster schemaVersion must be 1.");

            var ccrl = root.GetProperty("ccrl");
            var list = ReadString(ccrl, "list");
            var snapshot = ReadString(ccrl, "snapshot");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var pgnNames = new HashSet<string>(StringComparer.Ordinal) { CandidateName };
            var engines = ImmutableArray.CreateBuilder<RatedOpponent>();

            foreach (var engine in root.GetProperty("engines").EnumerateArray())
            {
                var opponent = ParseEngine(engine);
                if (!ids.Add(opponent.Id))
                    throw new UsageException($"Duplicate opponent ID '{opponent.Id}'.");
                if (!pgnNames.Add(opponent.PgnName))
                    throw new UsageException($"Duplicate or reserved PGN name '{opponent.PgnName}'.");

                engines.Add(opponent);
            }

            return new OpponentRoster(list, snapshot, engines.ToImmutable());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new UsageException($"Invalid opponent roster: {ex.Message}", ex);
        }
    }

    public OpponentRoster Select(RosterSelection selection, int requestedThreads)
    {
        var filters = selection.EngineFilters;
        ImmutableArray<RatedOpponent> selected;
        if (filters.IsEmpty)
        {
            selected = [.. Engines.Where(engine => engine.Enabled
                && (selection.MinElo is not { } min || engine.Rating >= min)
                && (selection.MaxElo is not { } max || engine.Rating <= max))];
        }
        else
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var filter in filters)
            {
                var matches = Engines.Where(engine => engine.Id == filter || engine.PgnName == filter).ToArray();
                if (matches.Length != 1)
                    throw new UsageException($"{(matches.Length == 0 ? "Unknown" : "Ambiguous")} opponent '{filter}'.");

                ids.Add(matches[0].Id);
            }

            selected = [.. Engines.Where(engine => ids.Contains(engine.Id))];
        }

        var roster = new OpponentRoster(CcrlList, CcrlSnapshot, selected);
        roster.ValidateMatch(requestedThreads, selection.AnchorMode);
        return roster;
    }

    public void ValidateMatch(int requestedThreads, AnchorMode mode)
    {
        if (Engines.IsEmpty)
            throw new UsageException("No opponents were selected.");
        if (!Enum.IsDefined(mode))
            throw new UsageException($"Unknown anchor mode: {mode}");

        foreach (var engine in Engines)
        {
            if (requestedThreads > 1 && !engine.SupportsThreads)
                throw new UsageException($"'{engine.PgnName}' does not support more than one thread.");
            if (mode == AnchorMode.Loose && engine.Uncertainty is null or <= 0)
                throw new UsageException($"Loose anchors require positive uncertainty for '{engine.PgnName}'.");
        }
    }

    private static RatedOpponent ParseEngine(JsonElement engine)
    {
        var id = ReadString(engine, "id");
        if (!DomainSyntax.IsSlug(id))
            throw new UsageException($"Opponent ID '{id}' must be a lowercase ASCII slug.");

        var source = engine.GetProperty("source");
        var commit = ReadString(source, "commit");
        if (!DomainSyntax.IsLowerHex(commit, 40))
            throw new UsageException($"'{id}' requires a 40-character lowercase hex source commit.");

        var options = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        if (engine.TryGetProperty("uciOptions", out var uciOptions))
        {
            foreach (var option in uciOptions.EnumerateObject())
            {
                if (!IsText(option.Name) || option.Name.Contains('=') || !IsText(option.Value.GetString()))
                    throw new UsageException($"'{id}' has an invalid UCI option.");
                if (option.Name == "Hash")
                    throw new UsageException($"'{id}' must set supportsHash instead of a Hash UCI option.");

                options.Add(option.Name, option.Value.GetString()!);
            }
        }

        decimal? uncertainty = engine.TryGetProperty("uncertainty", out var error) && error.ValueKind != JsonValueKind.Null
            ? ReadPositive(error, "uncertainty") : null;

        return new RatedOpponent(id, ReadString(engine, "pgnName"), ReadPositive(engine.GetProperty("elo"), "elo"),
            uncertainty, engine.TryGetProperty("supportsThreads", out var supportsThreads) && supportsThreads.GetBoolean(),
            engine.TryGetProperty("supportsHash", out var supportsHash) && supportsHash.GetBoolean(),
            options.ToImmutable(), ReadString(source, "repo"), ReadString(source, "tag"), commit, ReadString(source, "license"),
            !engine.TryGetProperty("enabled", out var enabled) || enabled.GetBoolean());
    }

    private static string ReadString(JsonElement element, string property) =>
        element.GetProperty(property).GetString() is { } value && IsText(value)
            ? value : throw new UsageException($"'{property}' must be non-empty text without control characters.");

    internal static bool IsText(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    private static decimal ReadPositive(JsonElement element, string property) =>
        element.TryGetDecimal(out var value) && value > 0
            ? value : throw new UsageException($"'{property}' must be a finite positive number.");
}
