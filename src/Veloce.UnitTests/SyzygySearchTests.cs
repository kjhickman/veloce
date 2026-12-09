using ChessLite;
using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Search;
using Veloce.Search.Transposition;
using Veloce.Tablebases;

namespace Veloce.UnitTests;

public class SyzygySearchTests
{
    private const string RookTakesKnightIntoWonTable = "4k3/8/8/8/8/4K3/8/R6n w - - 0 1";
    private const string KingTakesKnightIntoDrawnTable = "8/8/8/8/4k3/4N3/4P3/4K3 b - - 0 1";
    private const string QueenTakesKnightWithMate = "5n1k/8/7K/8/8/8/8/5Q2 w - - 0 1";
    private const string OnlyMoveTakesKnightIntoLostTable = "6Nk/8/5K2/8/8/8/8/7R b - - 0 1";

    private static readonly string ThreePieceTables = Path.Combine(AppContext.BaseDirectory, "TestData", "Syzygy");

    [Test]
    public async Task FindBestMove_WhenACaptureReachesAWonTable_ScoresATablebaseWinNotAMate()
    {
        var result = EngineWithTables(RookTakesKnightIntoWonTable).FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1h1");
        await Assert.That(result.Score.Value).IsEqualTo(Score.TablebaseWin - 1);
        await Assert.That(result.Score.MateIn).IsNull();
        await Assert.That(result.TablebaseHits).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_WithoutTables_NeverProbes()
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse(RookTakesKnightIntoWonTable));

        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.TablebaseHits).IsEqualTo(0);
        await Assert.That(result.Score.Value).IsLessThan(Score.DecisiveThreshold);
    }

    [Test]
    public async Task FindBestMove_WhenTheOnlySavingCaptureReachesADrawnTable_ScoresADraw()
    {
        var result = EngineWithTables(KingTakesKnightIntoDrawnTable).FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("e4e3");
        await Assert.That(result.Score.Value).IsEqualTo(0);
        await Assert.That(result.TablebaseHits).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_WhenACaptureIntoTheTablesMates_ScoresTheMate()
    {
        var result = EngineWithTables(QueenTakesKnightWithMate).FindBestMove(new SearchLimits(Depth: 3));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("f1f8");
        await Assert.That(result.Score.MateIn).IsEqualTo(1);
        await Assert.That(result.TablebaseHits).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_WhenTheOnlyMoveCapturesIntoALostTable_ScoresATablebaseLossNotAMate()
    {
        var result = EngineWithTables(OnlyMoveTakesKnightIntoLostTable).FindBestMove(new SearchLimits(Depth: 2));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("h8g8");
        await Assert.That(result.Score.Value).IsEqualTo(-Score.TablebaseWin + 1);
        await Assert.That(result.Score.MateIn).IsNull();
        await Assert.That(result.TablebaseHits).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_WhenAMateLiesBehindTheTablebaseWin_ScoresTheMate()
    {
        var result = EngineWithTables(OnlyMoveTakesKnightIntoLostTable).FindBestMove(new SearchLimits(Depth: 6));

        await Assert.That(result.Score.MateIn).IsEqualTo(-2);
        await Assert.That(result.TablebaseHits).IsGreaterThan(0);
    }

    [Test]
    [Arguments(2, 1)]
    [Arguments(3, 100)]
    public async Task FindBestMove_WhenTheProbeLimitOrProbeDepthExcludesThePosition_NeverProbes(int probeLimit, int probeDepth)
    {
        var engine = EngineWithTables(RookTakesKnightIntoWonTable);
        engine.SetSyzygyProbeLimit(probeLimit);
        engine.SetSyzygyProbeDepth(probeDepth);

        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.TablebaseHits).IsEqualTo(0);
        await Assert.That(result.Score.Value).IsLessThan(Score.DecisiveThreshold);
    }

    [Test]
    public async Task FindBestMove_WhenTheProbeLimitExceedsTheLoadedTables_ProbesBelowTheProbeDepth()
    {
        var engine = EngineWithTables(RookTakesKnightIntoWonTable);
        engine.SetSyzygyProbeDepth(100);

        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.TablebaseHits).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_AfterSyzygyPathIsCleared_NeverProbes()
    {
        var engine = EngineWithTables(RookTakesKnightIntoWonTable);
        engine.SetSyzygyPath(null);

        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.TablebaseHits).IsEqualTo(0);
    }

    [Test]
    public async Task FindBestMove_OnFourThreads_ScoresTheTablebaseWin()
    {
        var engine = EngineWithTables(RookTakesKnightIntoWonTable);
        engine.SetThreadCount(4);

        var result = engine.FindBestMove(new SearchLimits(Depth: 6));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1h1");
        await Assert.That(result.Score.Value).IsEqualTo(Score.TablebaseWin - 1);
        await Assert.That(result.TablebaseHits).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_WhenAHelperSharesTheDeadline_ReportsTablebaseHitsOfEveryWorker()
    {
        using var tables = SyzygyTablebases.Load(ThreePieceTables);
        var probing = new SyzygyProbing(tables, SyzygyProbing.DefaultProbeDepth, SyzygyProbing.DefaultProbeLimit, UseRule50: true);
        using var deadline = new SearchDeadline(CancellationToken.None);
        var helper = IterativeDeepening.Helper(new TranspositionTable(), new QuietHistory(), new PawnCorrectionHistory(), Network.Embedded, helperNumber: 1)
            .FindBestMove(new Game(Fen.Parse(RookTakesKnightIntoWonTable)), new SearchLimits(Depth: 4), probing, deadline);
        var completed = new List<SearchResult>();

        IterativeDeepening.Main(new TranspositionTable(), new QuietHistory(), new PawnCorrectionHistory(), Network.Embedded, TestReports.OnDepthCompleted(completed.Add))
            .FindBestMove(new Game(Fen.Parse(RookTakesKnightIntoWonTable)), new SearchLimits(Depth: 1), probing, deadline);

        await Assert.That(helper.TablebaseHits).IsGreaterThan(0);
        await Assert.That(completed[0].TablebaseHits).IsEqualTo(helper.TablebaseHits);
    }

    [Test]
    [Arguments(SyzygyWdl.Win, true, Score.TablebaseWin - 5, "Lower")]
    [Arguments(SyzygyWdl.CursedWin, true, 2, "Exact")]
    [Arguments(SyzygyWdl.Draw, true, 0, "Exact")]
    [Arguments(SyzygyWdl.BlessedLoss, true, -2, "Exact")]
    [Arguments(SyzygyWdl.Loss, true, -Score.TablebaseWin + 5, "Upper")]
    [Arguments(SyzygyWdl.CursedWin, false, Score.TablebaseWin - 5, "Lower")]
    [Arguments(SyzygyWdl.Draw, false, 0, "Exact")]
    [Arguments(SyzygyWdl.BlessedLoss, false, -Score.TablebaseWin + 5, "Upper")]
    public async Task ScoreAt_FivePliesFromTheRoot_DrawsCursedWinsOnlyUnderTheFiftyMoveRule(SyzygyWdl wdl, bool useRule50, int expectedScore, string expectedBound)
    {
        using var tables = SyzygyTablebases.Load(null);
        var probing = new SyzygyProbing(tables, SyzygyProbing.DefaultProbeDepth, SyzygyProbing.DefaultProbeLimit, useRule50);

        var (score, bound) = probing.ScoreAt(wdl, ply: 5);

        await Assert.That(score).IsEqualTo(expectedScore);
        await Assert.That(bound.ToString()).IsEqualTo(expectedBound);
    }

    private static VeloceEngine EngineWithTables(string fen)
    {
        var engine = new VeloceEngine();
        engine.SetSyzygyPath(ThreePieceTables);
        engine.SetPosition(Fen.Parse(fen));
        return engine;
    }
}
