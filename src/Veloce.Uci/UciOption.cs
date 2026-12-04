using Veloce.Engine;

namespace Veloce.Uci;

internal abstract record UciOption(string Name)
{
    public static readonly UciOption[] All =
    [
        new SpinOption("Threads", 1, 1, VeloceEngine.MaximumThreadCount, (engine, threads) => engine.SetThreadCount(threads)),
        new SpinOption("Hash", 16, 1, 16384, (engine, megabytes) => engine.SetHashSize(megabytes)),
        new ButtonOption("Clear Hash", engine => engine.ClearHash()),
        new CheckOption("UCI_AnalyseMode", false),
        new CheckOption("Ponder", false),
    ];

    public static UciOption? Find(string name)
    {
        return Array.Find(All, option => option.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public abstract string Declaration { get; }

    public abstract void Apply(VeloceEngine engine, string value);
}

internal sealed record SpinOption(string Name, int Default, int Min, int Max, Action<VeloceEngine, int> Set) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type spin default {Default} min {Min} max {Max}";

    public override void Apply(VeloceEngine engine, string value)
    {
        if (int.TryParse(value, out var parsed))
        {
            Set(engine, Math.Clamp(parsed, Min, Max));
        }
    }
}

internal sealed record CheckOption(string Name, bool Default) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type check default {(Default ? "true" : "false")}";

    public override void Apply(VeloceEngine engine, string value)
    {
    }
}

internal sealed record ButtonOption(string Name, Action<VeloceEngine> Press) : UciOption(Name)
{
    public override string Declaration => $"option name {Name} type button";

    public override void Apply(VeloceEngine engine, string value)
    {
        Press(engine);
    }
}
