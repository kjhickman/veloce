using Veloce.Engine;

namespace Veloce.Uci;

internal sealed class UciOptions(VeloceEngine engine)
{
    private const int DefaultMoveOverheadMilliseconds = 10;
    private readonly VeloceEngine _engine = engine;

    private static readonly UciOption[] All =
    [
        new SpinOption("Threads", 1, 1, VeloceEngine.MaximumThreadCount, static (options, threads) => options._engine.SetThreadCount(threads)),
        new SpinOption("Hash", 16, 1, 16384, static (options, megabytes) => options._engine.SetHashSize(megabytes)),
        new ButtonOption("Clear Hash", static options => options._engine.ClearHash()),
        new CheckOption("UCI_AnalyseMode", false),
        new CheckOption("Ponder", false),
        new SpinOption("Move Overhead", DefaultMoveOverheadMilliseconds, 0, 5000, static (options, milliseconds) => options.MoveOverheadMilliseconds = milliseconds),
        new StringOption("EvalFile", static (options, path) => options._engine.LoadNetwork(path)),
    ];

    public int MoveOverheadMilliseconds { get; private set; } = DefaultMoveOverheadMilliseconds;

    public static IEnumerable<string> Declarations => All.Select(option => option.Declaration);

    public void Set(string name, string value)
    {
        Array.Find(All, option => option.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Apply(this, value);
    }
}

internal abstract record UciOption(string Name)
{
    public abstract string Declaration { get; }

    public abstract void Apply(UciOptions options, string value);
}

internal sealed record SpinOption(string Name, int Default, int Min, int Max, Action<UciOptions, int> Set) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type spin default {Default} min {Min} max {Max}";

    public override void Apply(UciOptions options, string value)
    {
        if (int.TryParse(value, out var parsed))
        {
            Set(options, Math.Clamp(parsed, Min, Max));
        }
    }
}

internal sealed record CheckOption(string Name, bool Default) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type check default {(Default ? "true" : "false")}";

    public override void Apply(UciOptions options, string value)
    {
    }
}

internal sealed record StringOption(string Name, Action<UciOptions, string?> Set) : UciOption(Name)
{
    private const string EmptyValue = "<empty>";

    public override string Declaration => $"option name {Name} type string default {EmptyValue}";

    public override void Apply(UciOptions options, string value)
    {
        Set(options, value is "" or EmptyValue ? null : value);
    }
}

internal sealed record ButtonOption(string Name, Action<UciOptions> Press) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type button";

    public override void Apply(UciOptions options, string value)
    {
        Press(options);
    }
}
