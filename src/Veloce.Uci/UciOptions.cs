using System.Globalization;
using ChessLite.Uci;
using Veloce.Engine;

namespace Veloce.Uci;

internal sealed class UciOptions
{
    private const int DefaultMoveOverheadMilliseconds = 10;
    private const int DefaultMultiPv = 1;

    private readonly EngineOption[] _all;

    public UciOptions(VeloceEngine engine)
    {
        _all =
        [
            new SpinOption("Threads", 1, 1, VeloceEngine.MaximumThreadCount, engine.SetThreadCount),
            new SpinOption("Hash", 16, 1, 16384, engine.SetHashSize),
            new ButtonOption("Clear Hash", engine.ClearHash),
            new CheckOption(UciOptionNames.Ponder, false, enabled => Ponder = enabled),
            new CheckOption(UciOptionNames.Chess960, false, enabled => engine.Chess960 = enabled),
            new SpinOption(UciOptionNames.MultiPv, DefaultMultiPv, 1, 256, lines => MultiPv = lines),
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

    public IEnumerable<UciOption> Declarations => _all.Select(option => option.Declaration);

    public string? Set(string name, string value)
    {
        var option = Array.Find(_all, option => option.Declaration.Matches(name));
        if (option is null)
        {
            return $"unknown option: {name}";
        }

        return option.Apply(value) ? null : $"invalid value for {option.Declaration.Name}: {value}";
    }
}

internal abstract record EngineOption(UciOption Declaration)
{
    public abstract bool Apply(string value);
}

internal sealed record SpinOption(string Name, int Default, int Min, int Max, Action<int> Set) : EngineOption(new UciOption.Spin(Name, Default, Min, Max))
{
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

internal sealed record CheckOption(string Name, bool Default, Action<bool> Set) : EngineOption(new UciOption.Check(Name, Default))
{
    public override bool Apply(string value)
    {
        if (!bool.TryParse(value, out var parsed))
        {
            return false;
        }

        Set(parsed);
        return true;
    }
}

internal sealed record StringOption(string Name, Action<string?> Set) : EngineOption(new UciOption.Text(Name, ""))
{
    public override bool Apply(string value)
    {
        Set(value is "" or "<empty>" ? null : value);
        return true;
    }
}

internal sealed record ButtonOption(string Name, Action Press) : EngineOption(new UciOption.Button(Name))
{
    public override bool Apply(string value)
    {
        Press();
        return true;
    }
}
