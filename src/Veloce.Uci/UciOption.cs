using System.Globalization;
using Veloce.Engine;

namespace Veloce.Uci;

internal sealed class UciOptions(VeloceEngine engine)
{
    private const int DefaultMoveOverheadMilliseconds = 10;
    private const int DefaultMultiPv = 1;
    private readonly VeloceEngine _engine = engine;

    private static readonly UciOption[] All =
    [
        new SpinOption("Threads", 1, 1, VeloceEngine.MaximumThreadCount, static (options, threads) => options._engine.SetThreadCount(threads)),
        new SpinOption("Hash", 16, 1, 16384, static (options, megabytes) => options._engine.SetHashSize(megabytes)),
        new ButtonOption("Clear Hash", static options => options._engine.ClearHash()),
        new CheckOption("Ponder", false),
        new SpinOption("MultiPV", DefaultMultiPv, 1, 256, static (options, lines) => options.MultiPv = lines),
        new SpinOption("Move Overhead", DefaultMoveOverheadMilliseconds, 0, 5000, static (options, milliseconds) => options.MoveOverheadMilliseconds = milliseconds),
        new StringOption("EvalFile", static (options, path) => options._engine.LoadNetwork(path)),
        new StringOption("SyzygyPath", static (options, path) => options._engine.SetSyzygyPath(path)),
        new SpinOption("SyzygyProbeDepth", VeloceEngine.DefaultSyzygyProbeDepth, 1, VeloceEngine.MaximumSyzygyProbeDepth, static (options, depth) => options._engine.SetSyzygyProbeDepth(depth)),
        new CheckOption("Syzygy50MoveRule", true, static (options, enabled) => options._engine.SetSyzygy50MoveRule(enabled)),
        new SpinOption("SyzygyProbeLimit", VeloceEngine.DefaultSyzygyProbeLimit, 0, VeloceEngine.MaximumSyzygyProbeLimit, static (options, pieces) => options._engine.SetSyzygyProbeLimit(pieces)),
    ];

    public int MoveOverheadMilliseconds { get; private set; } = DefaultMoveOverheadMilliseconds;

    public int MultiPv { get; private set; } = DefaultMultiPv;

    public static IEnumerable<string> Declarations => All.Select(option => option.Declaration);

    public string? Set(string name, string value)
    {
        var option = Array.Find(All, option => option.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (option is null)
        {
            return $"unknown option: {name}";
        }

        return option.Apply(this, value) ? null : $"invalid value for {option.Name}: {value}";
    }
}

internal abstract record UciOption(string Name)
{
    public abstract string Declaration { get; }

    public abstract bool Apply(UciOptions options, string value);
}

internal sealed record SpinOption(string Name, int Default, int Min, int Max, Action<UciOptions, int> Set) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type spin default {Default} min {Min} max {Max}";

    public override bool Apply(UciOptions options, string value)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        Set(options, Math.Clamp(parsed, Min, Max));
        return true;
    }
}

internal sealed record CheckOption(string Name, bool Default, Action<UciOptions, bool>? Set = null) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type check default {(Default ? "true" : "false")}";

    public override bool Apply(UciOptions options, string value)
    {
        if (!bool.TryParse(value, out var parsed))
        {
            return false;
        }

        Set?.Invoke(options, parsed);
        return true;
    }
}

internal sealed record StringOption(string Name, Action<UciOptions, string?> Set) : UciOption(Name)
{
    private const string EmptyValue = "<empty>";

    public override string Declaration => $"option name {Name} type string default {EmptyValue}";

    public override bool Apply(UciOptions options, string value)
    {
        Set(options, value is "" or EmptyValue ? null : value);
        return true;
    }
}

internal sealed record ButtonOption(string Name, Action<UciOptions> Press) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type button";

    public override bool Apply(UciOptions options, string value)
    {
        Press(options);
        return true;
    }
}
