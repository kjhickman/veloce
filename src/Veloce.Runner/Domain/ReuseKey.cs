using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Veloce.Runner.Domain;

internal sealed record ReuseKey
{
    public const string Prefix = "Reuse key: ";
    private const NumberStyles EloStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    public ReuseKey(string candidateTree, string baselineTree, SprtBounds bounds, MatchSchedule schedule,
        OpeningBook book, string target, string runtime, bool ponder = false)
    {
        if (!IsTree(candidateTree) || !IsTree(baselineTree))
            throw new ArgumentException("Expected lowercase Git tree hashes for candidate and baseline.");
        if (!IsToken(target) || !IsToken(runtime))
            throw new ArgumentException("Reuse target and runtime must be nonempty tokens.");

        CandidateTree = candidateTree;
        BaselineTree = baselineTree;
        Bounds = bounds;
        Schedule = schedule;
        Book = book;
        Target = target;
        Runtime = runtime;
        Ponder = ponder;
    }

    public string CandidateTree { get; }
    public string BaselineTree { get; }
    public SprtBounds Bounds { get; }
    public MatchSchedule Schedule { get; }
    public OpeningBook Book { get; }
    public string Target { get; }
    public string Runtime { get; }
    public bool Ponder { get; }

    public MatchPlan.HeadToHead Plan => new(Schedule, Book, Bounds, Ponder);

    public string Format() => string.Create(CultureInfo.InvariantCulture,
        $"{Prefix}v={MatchPlan.RulesVersion} candidate={CandidateTree} baseline={BaselineTree} mode={ModeToken(Bounds.Mode)} tc={Schedule.TimeControl} rounds={Schedule.Rounds} threads={Schedule.EngineThreads} concurrency={Schedule.Concurrency} hash={Schedule.HashMegabytes}{(Ponder ? " ponder=on" : "")} elo0={Bounds.Elo0:0.############################} elo1={Bounds.Elo1:0.############################} book={Book.Token} target={Target} runtime={Runtime}");

    public static bool TryParse(string line, [NotNullWhen(true)] out ReuseKey? key)
    {
        key = null;
        if (!line.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in line[Prefix.Length..].Split(' '))
        {
            var split = token.IndexOf('=');
            if (split <= 0 || !IsToken(token[(split + 1)..]) || !fields.TryAdd(token[..split], token[(split + 1)..]))
                return false;
        }

        var ponder = fields.Remove("ponder", out var ponderToken);
        if (ponder && ponderToken != "on")
            return false;

        if (fields.Count != 14
            || fields.GetValueOrDefault("v") != MatchPlan.RulesVersion.ToString(CultureInfo.InvariantCulture)
            || !fields.TryGetValue("candidate", out var candidate)
            || !fields.TryGetValue("baseline", out var baseline)
            || fields.GetValueOrDefault("mode") is not ("gain" or "nonreg")
            || !fields.TryGetValue("tc", out var timeControl)
            || !TryPositiveInt(fields.GetValueOrDefault("rounds"), out var rounds)
            || !TryPositiveInt(fields.GetValueOrDefault("threads"), out var threads)
            || !TryPositiveInt(fields.GetValueOrDefault("concurrency"), out var concurrency)
            || !TryPositiveInt(fields.GetValueOrDefault("hash"), out var hashMegabytes)
            || !decimal.TryParse(fields.GetValueOrDefault("elo0"), EloStyle, CultureInfo.InvariantCulture, out var elo0)
            || !decimal.TryParse(fields.GetValueOrDefault("elo1"), EloStyle, CultureInfo.InvariantCulture, out var elo1)
            || !fields.TryGetValue("book", out var book)
            || !fields.TryGetValue("target", out var target)
            || !fields.TryGetValue("runtime", out var runtime))
            return false;

        try
        {
            var bounds = SprtBounds.Create(fields["mode"] == "gain" ? SprtMode.Gain : SprtMode.Nonreg, elo0, elo1);
            key = new ReuseKey(candidate, baseline, bounds,
                new MatchSchedule(TimeControl.Parse(timeControl), rounds, threads, concurrency, hashMegabytes), OpeningBook.ParseToken(book),
                target, runtime, ponder);
            return true;
        }
        catch (Exception ex) when (ex is UsageException or ArgumentException)
        {
            return false;
        }
    }

    private static string ModeToken(SprtMode mode) => mode == SprtMode.Gain ? "gain" : "nonreg";

    private static bool TryPositiveInt(string? text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

    private static bool IsTree(string tree) => DomainSyntax.IsLowerHex(tree, 40) || DomainSyntax.IsLowerHex(tree, 64);

    private static bool IsToken(string value) => value.Length > 0 && !value.Any(c => c == '=' || char.IsWhiteSpace(c) || char.IsControl(c));
}
