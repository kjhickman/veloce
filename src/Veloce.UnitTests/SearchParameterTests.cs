using Veloce.Engine;
using Veloce.Search;
using Veloce.Uci;

namespace Veloce.UnitTests;

public class SearchParameterTests
{
    [Test]
    public async Task Fields_EveryTunable_HasItsDefaultInsideANonEmptyRange()
    {
        var outOfRange = SearchParameterSet.Fields
            .Where(field => field.Min >= field.Max || field.Default < field.Min || field.Default > field.Max)
            .Select(field => field.UciName);

        await Assert.That(SearchParameterSet.Fields.IsEmpty).IsFalse();
        await Assert.That(outOfRange).IsEmpty();
    }

    [Test]
    public async Task Fields_RangeMinimums_KeepDivisorsPositiveAndTheReductionClampValid()
    {
        var nonPositiveDivisors = SearchParameterSet.Fields
            .Where(field => field.Info.Name.Contains("Divisor", StringComparison.Ordinal) && field.Min <= 0)
            .Select(field => field.UciName);

        await Assert.That(nonPositiveDivisors).IsEmpty();
        await Assert.That(Field(nameof(SearchParameterSet.LateMoveReductionMinDepth)).Min).IsGreaterThanOrEqualTo(2);
    }

    [Test]
    public async Task CreateLateMoveReductions_AtDefaults_MatchesTheOriginalFormula()
    {
        var reductions = new SearchParameterSet().CreateLateMoveReductions();

        var mismatches = new List<(int Depth, int Moves)>();
        for (var depth = 0; depth < Negamax.LateMoveReductionTableSize; depth++)
        {
            for (var moves = 0; moves < Negamax.LateMoveReductionTableSize; moves++)
            {
                var expected = depth == 0 || moves == 0 ? 0 : (int)(0.75 + Math.Log(depth) * Math.Log(moves) / 2.25);
                if (reductions[depth, moves] != expected)
                {
                    mismatches.Add((depth, moves));
                }
            }
        }

        await Assert.That(mismatches).IsEmpty();
    }

    [Test]
    public async Task CreateLateMoveReductions_WithTheLargestBase_ReducesMore()
    {
        var basePercent = Field(nameof(SearchParameterSet.LateMoveReductionBasePercent));

        var defaults = new SearchParameterSet().CreateLateMoveReductions();
        var raised = new SearchParameterSet().With(basePercent, basePercent.Max).CreateLateMoveReductions();

        await Assert.That(raised.Cast<int>().Sum()).IsGreaterThan(defaults.Cast<int>().Sum());
    }

    [Test]
    public async Task With_EachField_ChangesOnlyThatField()
    {
        var defaults = new SearchParameterSet();
        foreach (var field in SearchParameterSet.Fields)
        {
            var changed = defaults.With(field, field.Default == field.Max ? field.Min : field.Max);

            var differing = SearchParameterSet.Fields
                .Where(other => !Equals(other.Info.GetValue(changed), other.Info.GetValue(defaults)))
                .Select(other => other.UciName);

            await Assert.That(differing).IsEquivalentTo(new[] { field.UciName });
        }
    }

    [Test]
    public async Task TunableParameters_InTheStandardBuild_AreEmpty()
    {
        await Assert.That(VeloceEngine.TunableParameters.IsEmpty).IsTrue();
    }

    [Test]
    public async Task UciOptions_StandardOptions_DoNotUseTheTunablePrefix()
    {
        var prefixed = new UciOptions(new VeloceEngine()).Declarations
            .Where(declaration => declaration.StartsWith($"option name {TunableParameter.UciPrefix}", StringComparison.OrdinalIgnoreCase));

        await Assert.That(prefixed).IsEmpty();
    }

    private static TunableField Field(string name) => SearchParameterSet.Fields.Single(field => field.Info.Name == name);
}
