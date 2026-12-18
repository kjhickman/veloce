namespace Veloce.Engine;

public sealed record TunableParameter(string Name, int Default, int Min, int Max, Action<int> Set)
{
    public const string UciPrefix = "Tune_";
}
