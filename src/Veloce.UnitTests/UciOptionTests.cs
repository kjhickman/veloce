using Veloce.Engine;
using Veloce.Uci;
using Veloce.Uci.Commands;

namespace Veloce.UnitTests;

public class UciOptionTests
{
    [Test]
    [Arguments("0", 1)]
    [Arguments("3", 3)]
    [Arguments("99", 4)]
    public async Task SpinOption_Apply_ClampsToLimits(string value, int expected)
    {
        int? applied = null;
        var option = new SpinOption("Test", 1, 1, 4, (_, parsed) => applied = parsed);

        option.Apply(new UciOptions(new VeloceEngine()), value);

        await Assert.That(applied).IsEqualTo(expected);
    }

    [Test]
    public async Task SpinOption_Apply_RejectsNonNumericValue()
    {
        int? applied = null;
        var option = new SpinOption("Test", 1, 1, 4, (_, parsed) => applied = parsed);

        var accepted = option.Apply(new UciOptions(new VeloceEngine()), "many");

        await Assert.That(accepted).IsFalse();
        await Assert.That(applied).IsNull();
    }

    [Test]
    [Arguments("1000", 1000)]
    [Arguments("9000", 5000)]
    [Arguments("-5", 0)]
    [Arguments("many", 10)]
    public async Task SetOption_MoveOverhead_StoresClampedValue(string value, int expected)
    {
        var options = new UciOptions(new VeloceEngine());

        SetOptionCommand.Handle(options, new UciWriter(TextWriter.Null), $"setoption name Move Overhead value {value}".Split(' '));

        await Assert.That(options.MoveOverheadMilliseconds).IsEqualTo(expected);
    }

    [Test]
    [Arguments("setoption name Hsh value 256", "info string unknown option: Hsh")]
    [Arguments("setoption name Hash value lots", "info string invalid value for Hash: lots")]
    [Arguments("setoption name Ponder value maybe", "info string invalid value for Ponder: maybe")]
    public async Task SetOption_Unapplied_ReportsInfoString(string command, string expected)
    {
        using var transcript = new StringWriter();

        SetOptionCommand.Handle(new UciOptions(new VeloceEngine()), new UciWriter(transcript), command.Split(' '));

        await Assert.That(transcript.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
            .IsEquivalentTo(new[] { expected });
    }

    [Test]
    [Arguments("setoption name Hash value 64")]
    [Arguments("setoption name ponder value true")]
    [Arguments("setoption name Ponder value FALSE")]
    [Arguments("setoption name Clear Hash")]
    public async Task SetOption_Applied_PrintsNothing(string command)
    {
        using var transcript = new StringWriter();

        SetOptionCommand.Handle(new UciOptions(new VeloceEngine()), new UciWriter(transcript), command.Split(' '));

        await Assert.That(transcript.ToString()).IsEmpty();
    }

    [Test]
    [Arguments("")]
    [Arguments("<empty>")]
    public async Task SetOption_EvalFileEmpty_RestoresEmbeddedNetwork(string value)
    {
        using var file = new TempFile(TestNetworks.ConstantEvalScaleFile());
        var engine = new VeloceEngine();
        var options = new UciOptions(engine);
        options.Set("EvalFile", file.Path);

        options.Set("EvalFile", value);

        await Assert.That(engine.Evaluate()).IsEqualTo(new VeloceEngine().Evaluate());
    }
}
