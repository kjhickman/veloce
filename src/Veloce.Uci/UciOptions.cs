using System.Globalization;
using Veloce.Engine;

namespace Veloce.Uci;

internal sealed class UciOptions
{
    private const int DefaultMoveOverheadMilliseconds = 10;
    private const int DefaultMultiPv = 1;

    private readonly UciOption[] _all;

    public UciOptions(VeloceEngine engine)
    {
        _all =
        [
            new SpinOption("Threads", 1, 1, VeloceEngine.MaximumThreadCount, engine.SetThreadCount),
            new SpinOption("Hash", 16, 1, 16384, engine.SetHashSize),
            new ButtonOption("Clear Hash", engine.ClearHash),
            new CheckOption("Ponder", false, enabled => Ponder = enabled),
            new CheckOption("UCI_Chess960", false, enabled => engine.Chess960 = enabled),
            new SpinOption("MultiPV", DefaultMultiPv, 1, 256, lines => MultiPv = lines),
            new SpinOption("Move Overhead", DefaultMoveOverheadMilliseconds, 0, 5000, milliseconds => MoveOverheadMilliseconds = milliseconds),
            new StringOption("EvalFile", engine.LoadNetwork),
            new StringOption("SyzygyPath", engine.SetSyzygyPath),
            new SpinOption("SyzygyProbeDepth", VeloceEngine.DefaultSyzygyProbeDepth, 1, VeloceEngine.MaximumSyzygyProbeDepth, engine.SetSyzygyProbeDepth),
            new CheckOption("Syzygy50MoveRule", true, engine.SetSyzygy50MoveRule),
            new SpinOption("SyzygyProbeLimit", VeloceEngine.DefaultSyzygyProbeLimit, 0, VeloceEngine.MaximumSyzygyProbeLimit, engine.SetSyzygyProbeLimit),
            .. VeloceEngine.TunableParameters.Select(parameter => new SpinOption(parameter.Name, parameter.Default, parameter.Min, parameter.Max, parameter.Set)),
        ];
    }

    public int MoveOverheadMilliseconds { get; private set; } = DefaultMoveOverheadMilliseconds;

    public int MultiPv { get; private set; } = DefaultMultiPv;

    public bool Ponder { get; private set; }

    public IEnumerable<string> Declarations => _all.Select(option => option.Declaration);

    public string? Set(string name, string value)
    {
        var option = Array.Find(_all, option => option.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (option is null)
        {
            return $"unknown option: {name}";
        }

        return option.Apply(value) ? null : $"invalid value for {option.Name}: {value}";
    }
}

internal abstract record UciOption(string Name)
{
    public abstract string Declaration { get; }

    public abstract bool Apply(string value);
}

internal sealed record SpinOption(string Name, int Default, int Min, int Max, Action<int> Set) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type spin default {Default} min {Min} max {Max}";

    public override bool Apply(string value)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        Set(Math.Clamp(parsed, Min, Max));
        return true;
    }
}

internal sealed record CheckOption(string Name, bool Default, Action<bool>? Set = null) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type check default {(Default ? "true" : "false")}";

    public override bool Apply(string value)
    {
        if (!bool.TryParse(value, out var parsed))
        {
            return false;
        }

        Set?.Invoke(parsed);
        return true;
    }
}

internal sealed record StringOption(string Name, Action<string?> Set) : UciOption(Name)
{
    private const string EmptyValue = "<empty>";

    public override string Declaration => $"option name {Name} type string default {EmptyValue}";

    public override bool Apply(string value)
    {
        Set(value is "" or EmptyValue ? null : value);
        return true;
    }
}

internal sealed record ButtonOption(string Name, Action Press) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type button";

    public override bool Apply(string value)
    {
        Press();
        return true;
    }
}
