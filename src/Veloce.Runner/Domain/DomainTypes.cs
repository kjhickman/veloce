using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Veloce.Runner.Domain;

internal sealed class RunnerException(string message, Exception? inner = null) : Exception(message, inner);

internal sealed class UsageException(string message, Exception? inner = null) : Exception(message, inner);

internal enum SourcePolicy { Clean, Dirty }
internal enum SprtMode { Gain, Nonreg }
internal enum SprtDecision { H0, H1 }
internal enum AnchorMode { Fixed, Loose }

internal sealed record SprtBounds
{
    private SprtBounds(SprtMode mode, decimal elo0, decimal elo1)
    {
        Mode = mode;
        Elo0 = elo0;
        Elo1 = elo1;
    }

    public SprtMode Mode { get; }
    public decimal Elo0 { get; }
    public decimal Elo1 { get; }
    public decimal Alpha => 0.05m;
    public decimal Beta => 0.05m;
    public string Model => "normalized";

    public static SprtBounds Create(SprtMode mode, decimal? elo0 = null, decimal? elo1 = null)
    {
        var (defaultElo0, defaultElo1) = mode switch
        {
            SprtMode.Gain => (0m, 10m),
            SprtMode.Nonreg => (-10m, 0m),
            _ => throw new UsageException($"Unknown SPRT mode: {mode}")
        };

        var lower = elo0 ?? defaultElo0;
        var upper = elo1 ?? defaultElo1;
        if (lower >= upper)
            throw new UsageException("SPRT requires elo0 < elo1.");

        return new SprtBounds(mode, lower, upper);
    }
}

internal sealed partial record TimeControl
{
    private TimeControl(string value) => Value = value;

    public string Value { get; }

    public static TimeControl Parse(string value)
    {
        var match = TimeControlSyntax().Match(value);
        if (!match.Success
            || (match.Groups["moves"].Success && (!long.TryParse(match.Groups["moves"].ValueSpan,
                NumberStyles.None, CultureInfo.InvariantCulture, out var moves) || moves < 1))
            || !TryMilliseconds(match.Groups["minutes"], 60_000, out var minutes)
            || !TryMilliseconds(match.Groups["seconds"], 1_000, out var seconds)
            || !TryMilliseconds(match.Groups["increment"], 1_000, out var increment)
            || minutes + seconds + increment is <= 0 or > long.MaxValue)
        {
            throw new UsageException($"Invalid fastchess time control: '{value}'. Use a positive base time or increment.");
        }

        return new TimeControl(value);
    }

    public override string ToString() => Value;

    private static bool TryMilliseconds(Group part, int units, out decimal milliseconds)
    {
        milliseconds = 0;
        if (!part.Success)
            return true;

        if (!decimal.TryParse(part.ValueSpan, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out var value) || value > long.MaxValue)
            return false;

        milliseconds = decimal.Round(value * units, 0, MidpointRounding.AwayFromZero);
        return true;
    }

    private const string Duration = @"(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE]-?[0-9]+)?";

    [GeneratedRegex(@"\A(?:(?:(?<moves>[0-9]+)|inf|infinite)/)?(?:(?<minutes>" + Duration +
        @"):)?(?<seconds>" + Duration + @")s?(?:\+(?<increment>" + Duration + @")s?)?\z")]
    private static partial Regex TimeControlSyntax();
}

internal sealed record PlayOptions
{
    private PlayOptions(TimeControl timeControl, int rounds, int engineThreads, int? concurrency)
    {
        TimeControl = timeControl;
        Rounds = rounds;
        EngineThreads = engineThreads;
        Concurrency = concurrency;
    }

    public TimeControl TimeControl { get; }
    public int Rounds { get; }
    public int EngineThreads { get; }
    public int? Concurrency { get; }

    public static PlayOptions Create(string timeControl, int rounds, int engineThreads = 1, int? concurrency = null)
    {
        if (rounds < 1)
            throw new UsageException("Rounds must be positive.");

        return new PlayOptions(TimeControl.Parse(timeControl), rounds, Math.Max(1, engineThreads),
            concurrency is > 0 ? concurrency : null);
    }
}

internal sealed record RosterSelection
{
    public RosterSelection(string? file = null, string? localOpponentsDirectory = null,
        ImmutableArray<string> engineFilters = default, decimal? minElo = null, decimal? maxElo = null,
        AnchorMode anchorMode = AnchorMode.Loose, int simulations = 1000)
    {
        if (minElo > maxElo)
            throw new UsageException("Minimum Elo cannot exceed maximum Elo.");
        if (!Enum.IsDefined(anchorMode))
            throw new UsageException($"Unknown anchor mode: {anchorMode}");
        if (simulations < 1)
            throw new UsageException("Simulations must be positive.");

        File = file;
        LocalOpponentsDirectory = localOpponentsDirectory;
        EngineFilters = engineFilters.IsDefault ? [] : engineFilters;
        MinElo = minElo;
        MaxElo = maxElo;
        AnchorMode = anchorMode;
        Simulations = simulations;
    }

    public string? File { get; }
    public string? LocalOpponentsDirectory { get; }
    public ImmutableArray<string> EngineFilters { get; }
    public decimal? MinElo { get; }
    public decimal? MaxElo { get; }
    public AnchorMode AnchorMode { get; }
    public int Simulations { get; }
}

internal sealed record FlyApp
{
    public FlyApp(string organization = "personal", string name = "veloce-runner")
    {
        if (!DomainSyntax.IsSlug(organization) || !DomainSyntax.IsSlug(name))
            throw new UsageException("Fly app and organization names must be lowercase ASCII slugs.");

        Organization = organization;
        Name = name;
    }

    public string Organization { get; }
    public string Name { get; }
}

internal sealed record FlyVm
{
    public FlyVm(string preset = "performance-16x", string region = "iad")
    {
        VirtualCpus = preset switch
        {
            "shared-cpu-1x" or "performance-1x" => 1,
            "shared-cpu-2x" or "performance-2x" => 2,
            "shared-cpu-4x" or "performance-4x" => 4,
            "shared-cpu-6x" or "performance-6x" => 6,
            "shared-cpu-8x" or "performance-8x" => 8,
            "performance-10x" => 10,
            "performance-12x" => 12,
            "performance-14x" => 14,
            "performance-16x" => 16,
            _ => throw new UsageException($"Unknown Fly VM preset: '{preset}'.")
        };

        if (region is not { Length: 3 } || !region.All(char.IsAsciiLetterLower))
            throw new UsageException($"Invalid Fly region: '{region}'.");

        Preset = preset;
        Region = region;
    }

    public string Preset { get; }
    public int VirtualCpus { get; }
    public string Region { get; }
}

internal sealed record ImageDigest
{
    public ImageDigest(string reference)
    {
        const string registry = "registry.fly.io/";
        const string separator = "@sha256:";
        var index = reference.IndexOf(separator, StringComparison.Ordinal);
        if (index < 0 || !DomainSyntax.IsLowerHex(reference.AsSpan(index + separator.Length), 64)
            || (index != 0 && (!reference.StartsWith(registry, StringComparison.Ordinal) || index <= registry.Length
                || !DomainSyntax.IsSlug(reference[registry.Length..index]))))
        {
            throw new UsageException("Use an immutable Fly image reference, registry.fly.io/<app>@sha256:<digest>.");
        }

        Reference = reference;
    }

    public string Reference { get; }
}

internal abstract record Target
{
    private Target() { }

    public sealed record Local : Target;

    public sealed record Fly : Target
    {
        public Fly(FlyApp app, FlyVm vm, ImageDigest? image = null, int maxSeconds = 43_200)
        {
            if (maxSeconds < 300)
                throw new UsageException("The Fly watchdog must be at least 300 seconds.");

            App = app;
            Vm = vm;
            Image = image;
            MaxSeconds = maxSeconds;
        }

        public FlyApp App { get; }
        public FlyVm Vm { get; }
        public ImageDigest? Image { get; }
        public int MaxSeconds { get; }
    }
}

internal abstract record RunRequest
{
    private RunRequest(SourcePolicy source, PlayOptions play, Target target)
    {
        if (!Enum.IsDefined(source))
            throw new UsageException($"Unknown source policy: {source}");

        Source = source;
        Play = play;
        Target = target;
    }

    public SourcePolicy Source { get; }
    public PlayOptions Play { get; }
    public Target Target { get; }

    public sealed record Sprt(SourcePolicy Source, PlayOptions Play, Target Target, SprtBounds Bounds, bool Reuse)
        : RunRequest(Source, Play, Target);

    public sealed record Gauntlet(SourcePolicy Source, PlayOptions Play, Target Target, RosterSelection Roster)
        : RunRequest(Source, Play, Target);
}

internal sealed record MatchSchedule
{
    public MatchSchedule(TimeControl timeControl, int rounds, int engineThreads, int concurrency)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rounds, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(engineThreads, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(concurrency, 1);

        TimeControl = timeControl;
        Rounds = rounds;
        EngineThreads = engineThreads;
        Concurrency = concurrency;
    }

    public TimeControl TimeControl { get; }
    public int Rounds { get; }
    public int EngineThreads { get; }
    public int Concurrency { get; }
}

internal static class ConcurrencyPolicy
{
    public static int Compute(int availableCores, int engineThreads) =>
        Math.Max(1, (Math.Max(1, availableCores) - 1) / Math.Max(1, engineThreads));
}

internal abstract record MatchPlan
{
    internal const int RulesVersion = 2;

    private MatchPlan(MatchSchedule schedule, string bookSha256)
    {
        if (!DomainSyntax.IsLowerHex(bookSha256, 64))
            throw new ArgumentException("Expected a lowercase SHA-256 opening book digest.", nameof(bookSha256));

        Schedule = schedule;
        BookSha256 = bookSha256;
    }

    public MatchSchedule Schedule { get; }
    public string BookSha256 { get; }

    public sealed record Sprt(MatchSchedule Schedule, string BookSha256, SprtBounds Bounds)
        : MatchPlan(Schedule, BookSha256);

    public sealed record Gauntlet : MatchPlan
    {
        public Gauntlet(MatchSchedule schedule, string bookSha256, OpponentRoster roster,
            AnchorMode anchorMode = AnchorMode.Loose, int simulations = 1000) : base(schedule, bookSha256)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(simulations, 1);
            roster.ValidateMatch(schedule.EngineThreads, anchorMode);

            Roster = roster;
            AnchorMode = anchorMode;
            Simulations = simulations;
        }

        public OpponentRoster Roster { get; }
        public AnchorMode AnchorMode { get; }
        public int Simulations { get; }
    }
}

internal sealed record RunId
{
    private const string TimestampFormat = "yyyyMMdd-HHmmss";

    private RunId(string value) => Value = value;

    public string Value { get; }

    public static RunId New() => new(string.Create(CultureInfo.InvariantCulture,
        $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}")[..24]);

    public static RunId Parse(string value)
    {
        if (value is not { Length: 24 } || value[15] != '-'
            || !DomainSyntax.IsLowerHex(value.AsSpan(16), 8)
            || !DateTime.TryParseExact(value.AsSpan(0, 15), TimestampFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var timestamp)
            || !value.AsSpan(0, 15).SequenceEqual(timestamp.ToString(TimestampFormat, CultureInfo.InvariantCulture)))
            throw new UsageException($"Invalid run ID: '{value}'.");

        return new RunId(value);
    }

    public override string ToString() => Value;
}

internal sealed record PreparedJob(RunId Id, MatchPlan Match, string EngineDirectory);
internal sealed record RunLine(string Text, bool IsError);

internal abstract record RunOutcome(string ResultDirectory)
{
    public sealed record Decided(string ResultDirectory, SprtDecision Decision, bool Reused) : RunOutcome(ResultDirectory);
    public sealed record Inconclusive(string ResultDirectory) : RunOutcome(ResultDirectory);
    public sealed record Rated(string ResultDirectory, EngineRating Veloce) : RunOutcome(ResultDirectory);
    public sealed record Failed(string ResultDirectory, string Diagnostic) : RunOutcome(ResultDirectory);
}

internal sealed record EngineRating(string Player, decimal Elo, decimal? Error, int Played);
internal sealed record OrdoReport(ImmutableArray<EngineRating> Rows, EngineRating Veloce);

internal static class DomainSyntax
{
    public static bool IsSlug(string? value) => value is { Length: > 0 }
        && char.IsAsciiLetterOrDigit(value[0]) && char.IsAsciiLetterOrDigit(value[^1])
        && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    public static bool IsLowerHex(ReadOnlySpan<char> value, int length) =>
        value.Length == length && !value.ContainsAnyExcept("0123456789abcdef");
}
