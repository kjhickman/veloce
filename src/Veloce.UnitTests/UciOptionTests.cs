using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Uci;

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
        var option = new SpinOption("Test", 1, 1, 4, parsed => applied = parsed);

        option.Apply(value);

        await Assert.That(applied).IsEqualTo(expected);
    }

    [Test]
    public async Task SpinOption_Apply_RejectsNonNumericValue()
    {
        int? applied = null;
        var option = new SpinOption("Test", 1, 1, 4, parsed => applied = parsed);

        var accepted = option.Apply("many");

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

        await TestCommands.Handle($"setoption name Move Overhead value {value}", new VeloceEngine(), options);

        await Assert.That(options.MoveOverheadMilliseconds).IsEqualTo(expected);
    }

    [Test]
    [Arguments("setoption name Hsh value 256", "info string unknown option: Hsh")]
    [Arguments("setoption name Hash value lots", "info string invalid value for Hash: lots")]
    [Arguments("setoption name Ponder value maybe", "info string invalid value for Ponder: maybe")]
    [Arguments("setoption name Hash", "info string invalid value for Hash: ")]
    [Arguments("setoption name Hash value <empty>", "info string invalid value for Hash: ")]
    [Arguments("setoption value 64 name Hash", "info string invalid value for Hash: ")]
    public async Task SetOption_Unapplied_ReportsInfoString(string command, string expected)
    {
        var lines = await TestCommands.Handle(command, new VeloceEngine());

        await Assert.That(lines).IsEquivalentTo(new[] { expected });
    }

    [Test]
    [Arguments("setoption name Hash value 64")]
    [Arguments("setoption name ponder value true")]
    [Arguments("setoption name Ponder value FALSE")]
    [Arguments("setoption name UCI_Chess960 value true")]
    [Arguments("setoption name Clear Hash")]
    [Arguments("setoption name")]
    public async Task SetOption_AppliedOrWithoutAName_PrintsNothing(string command)
    {
        var lines = await TestCommands.Handle(command, new VeloceEngine());

        await Assert.That(lines).IsEmpty();
    }

    [Test]
    [Arguments("setoption name EvalFile")]
    [Arguments("setoption name EvalFile value")]
    [Arguments("setoption name EvalFile value <empty>")]
    public async Task SetOption_EvalFileEmpty_RestoresEmbeddedNetwork(string command)
    {
        using var file = new TempFile(TestNetworks.ConstantEvalScaleFile());
        var engine = new VeloceEngine();
        var options = new UciOptions(engine);
        options.Set("EvalFile", file.Path);

        await TestCommands.Handle(command, engine, options);

        await Assert.That(engine.Evaluate()).IsEqualTo(new VeloceEngine().Evaluate());
    }

    [Test]
    public async Task SetOption_EvalFileWithTwoSpacesInARowInItsPath_LoadsTheFile()
    {
        using var directory = new TempDirectory();
        var path = directory.Write("two  spaces.nnue", TestNetworks.ConstantEvalScaleFile());
        var engine = new VeloceEngine();

        await TestCommands.Handle($"setoption name EvalFile value {path}", engine);

        await Assert.That(engine.Evaluate()).IsEqualTo(Network.EvalScale);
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

        await TestCommands.Handle($"setoption name {name} value {value}", engine, options);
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
