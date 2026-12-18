using System.Collections.Immutable;
using System.Reflection;
using Veloce.Engine;

namespace Veloce.Search;

internal struct SearchParameterSet
{
    [Tunable(1, 6)] public int NullMoveMinDepth = 3;
    [Tunable(1, 6)] public int NullMoveBaseReduction = 3;
    [Tunable(2, 8)] public int NullMoveDepthDivisor = 4;
    [Tunable(50, 400)] public int NullMoveEvalMarginDivisor = 200;
    [Tunable(0, 5)] public int NullMoveMaxEvalMarginReduction = 2;

    [Tunable(3, 12)] public int ReverseFutilityMaxDepth = 7;
    [Tunable(30, 330)] public int ReverseFutilityMargin = 80;

    [Tunable(1, 6)] public int QuietMovePruningMaxDepth = 3;
    [Tunable(0, 10)] public int LateMovePruningBaseThreshold = 3;
    [Tunable(40, 250)] public int FutilityMargin = 100;

    [Tunable(4, 12)] public int SeePruningMaxDepth = 8;
    [Tunable(20, 150)] public int QuietSeePruningMargin = 64;
    [Tunable(5, 60)] public int CaptureSeePruningMargin = 20;

    [Tunable(2, 5)] public int LateMoveReductionMinDepth = 3;
    [Tunable(1, 5)] public int LateMoveReductionMinSearchedMoves = 2;
    [Tunable(2_048, 16_384)] public int LateMoveReductionHistoryDivisor = 8_192;
    [Tunable(25, 150)] public int LateMoveReductionBasePercent = 75;
    [Tunable(150, 400)] public int LateMoveReductionDivisorPercent = 225;

    [Tunable(5, 12)] public int SingularMinDepth = 8;
    [Tunable(1, 6)] public int SingularTableDepthMargin = 3;
    [Tunable(1, 6)] public int SingularMarginPerDepth = 2;

    [Tunable(2, 8)] public int InternalIterativeReductionMinDepth = 4;

    [Tunable(8, 60)] public int InitialAspirationWindow = 25;

    [Tunable(4, 48)] public int HistoryBonusDepthSquared = 16;
    [Tunable(0, 96)] public int HistoryBonusDepth = 32;
    [Tunable(0, 64)] public int HistoryBonusBase = 16;
    [Tunable(400, 2_400)] public int HistoryMaxBonus = 1_200;

    public SearchParameterSet() { }

    internal static ImmutableArray<TunableField> Fields { get; } = ReflectFields();

    internal readonly SearchParameterSet With(TunableField field, int value)
    {
        object copy = this;
        field.Info.SetValue(copy, value);
        return (SearchParameterSet)copy;
    }

    internal readonly int[,] CreateLateMoveReductions()
    {
        var reductions = new int[Negamax.LateMoveReductionTableSize, Negamax.LateMoveReductionTableSize];
        var basis = LateMoveReductionBasePercent / 100.0;
        var divisor = LateMoveReductionDivisorPercent / 100.0;
        for (var depth = 1; depth < Negamax.LateMoveReductionTableSize; depth++)
        {
            for (var searchedMoves = 1; searchedMoves < Negamax.LateMoveReductionTableSize; searchedMoves++)
            {
                reductions[depth, searchedMoves] = (int)(basis + Math.Log(depth) * Math.Log(searchedMoves) / divisor);
            }
        }

        return reductions;
    }

    private static ImmutableArray<TunableField> ReflectFields()
    {
        object defaults = new SearchParameterSet();
        return [.. typeof(SearchParameterSet).GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Select(info => info.GetCustomAttribute<TunableAttribute>() is { } range
                ? new TunableField(info, (int)info.GetValue(defaults)!, range.Min, range.Max)
                : throw new InvalidOperationException($"{info.Name} has no tunable range"))];
    }
}

[AttributeUsage(AttributeTargets.Field)]
internal sealed class TunableAttribute(int min, int max) : Attribute
{
    public int Min { get; } = min;

    public int Max { get; } = max;
}

internal sealed record TunableField(FieldInfo Info, int Default, int Min, int Max)
{
    public string UciName => TunableParameter.UciPrefix + Info.Name;
}

internal static class SearchParameters
{
#if TUNE
    public static SearchParameterSet Current = new();
    public static int[,] LateMoveReductions = Current.CreateLateMoveReductions();

    public static ImmutableArray<TunableParameter> Declared { get; } =
        [.. SearchParameterSet.Fields.Select(field => new TunableParameter(field.UciName, field.Default, field.Min, field.Max, value => Set(field, value)))];

    private static void Set(TunableField field, int value)
    {
        Current = Current.With(field, value);
        LateMoveReductions = Current.CreateLateMoveReductions();
    }
#else
    public static readonly SearchParameterSet Current = new();
    public static readonly int[,] LateMoveReductions = Current.CreateLateMoveReductions();

    public static ImmutableArray<TunableParameter> Declared => [];
#endif
}
