using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Uci;
using Veloce.Uci.Commands;

namespace Veloce.UnitTests;

public class UciOptionTests
{
    private const string KingAndPawnWin = "4k3/8/8/8/8/8/4P3/4K3 w - - 0 1";
    private const string QueenWinTooLateForTheFiftyMoveRule = "8/8/8/8/8/8/1k6/3QK3 w - - 98 80";
    private const string RookTakesKnightIntoWonTable = "4k3/8/8/8/8/4K3/8/R6n w - - 0 1";

    private static readonly string ThreePieceTables = Path.Combine(AppContext.BaseDirectory, "TestData", "Syzygy");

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

    [Test]
    public async Task SetOption_SyzygyPath_MakesTheSearchUseTheTables()
    {
        var engine = new VeloceEngine();
        var options = new UciOptions(engine);
        engine.SetPosition(Fen.Parse(KingAndPawnWin));

        options.Set("SyzygyPath", ThreePieceTables);
        var result = engine.FindBestMove(new SearchLimits(Depth: 2));

        await Assert.That(result.Score).IsEqualTo(new Score(Score.TablebaseWin));
        await Assert.That(result.TablebaseHits).IsEqualTo(6);
    }

    [Test]
    [Arguments("SyzygyPath", "")]
    [Arguments("SyzygyPath", "<empty>")]
    [Arguments("SyzygyProbeLimit", "2")]
    [Arguments("SyzygyProbeLimit", "0")]
    public async Task SetOption_SyzygyPathEmptyOrProbeLimitBelowThePieceCount_StopsProbing(string name, string value)
    {
        var engine = new VeloceEngine();
        var options = new UciOptions(engine);
        engine.SetPosition(Fen.Parse(KingAndPawnWin));
        options.Set("SyzygyPath", ThreePieceTables);

        options.Set(name, value);
        var result = engine.FindBestMove(new SearchLimits(Depth: 2));

        await Assert.That(result.TablebaseHits).IsEqualTo(0);
        await Assert.That(result.Score.Value).IsLessThan(Score.DecisiveThreshold);
    }

    [Test]
    [Arguments("true", 0)]
    [Arguments("false", Score.TablebaseWin)]
    public async Task SetOption_Syzygy50MoveRule_DecidesWhetherALateWinIsADraw(string value, int expectedScore)
    {
        var engine = new VeloceEngine();
        var options = new UciOptions(engine);
        engine.SetPosition(Fen.Parse(QueenWinTooLateForTheFiftyMoveRule));
        options.Set("SyzygyPath", ThreePieceTables);

        options.Set("Syzygy50MoveRule", value);
        var result = engine.FindBestMove(new SearchLimits(Depth: 2));

        await Assert.That(result.Score).IsEqualTo(new Score(expectedScore));
    }

    [Test]
    [Arguments("1", true)]
    [Arguments("100", false)]
    public async Task SetOption_SyzygyProbeDepth_SetsTheShallowestProbedDepthAtTheProbeLimit(string value, bool expectedToProbe)
    {
        var engine = new VeloceEngine();
        var options = new UciOptions(engine);
        engine.SetPosition(Fen.Parse(RookTakesKnightIntoWonTable));
        options.Set("SyzygyPath", ThreePieceTables);
        options.Set("SyzygyProbeLimit", "3");

        options.Set("SyzygyProbeDepth", value);
        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.TablebaseHits > 0).IsEqualTo(expectedToProbe);
    }
}
