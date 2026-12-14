using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.Syzygy;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Search;
using Veloce.Search.Transposition;

namespace Veloce.UnitTests;

public class SyzygySearchTests
{
    private const string RookTakesKnightIntoWonTable = "4k3/8/8/8/8/4K3/8/R6n w - - 0 1";
    private const string KingTakesKnightIntoDrawnTable = "8/8/8/8/4k3/4N3/4P3/4K3 b - - 0 1";
    private const string QueenTakesKnightWithMate = "5n1k/8/7K/8/8/8/8/5Q2 w - - 0 1";
    private const string OnlyMoveTakesKnightIntoLostTable = "6Nk/8/5K2/8/8/8/8/7R b - - 0 1";

    private const string KingAndPawnWinsOnlyByKingAdvance = "4k3/8/8/8/8/8/4P3/4K3 w - - 0 1";
    private const string KingAndPawnDraw = "8/8/8/8/8/4k3/4P3/4K3 w - - 0 1";
    private const string QueenLoss = "8/8/8/8/8/8/1k6/3QK3 b - - 0 1";
    private const string QueenWinTooLateForTheFiftyMoveRule = "8/8/8/8/8/8/1k6/3QK3 w - - 98 80";
    private const string PawnPushOrKingMoveWins = "4k3/8/4K3/8/4P3/8/8/8 w - - 0 1";

    private static readonly string[] KingAdvances = ["e1d2", "e1f2"];
    private static readonly string[] KingAndPawnDrawingMoves = ["e2e3", "e2e4", "e1d1", "e1f1"];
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
        var probing = new SyzygyProbing(tables, VeloceEngine.DefaultSyzygyProbeDepth, VeloceEngine.DefaultSyzygyProbeLimit, UseRule50: true);
        using var deadline = new SearchDeadline(CancellationToken.None);
        var helper = new SearchWorker(new TranspositionTable(), threadNumber: 1)
            .FindBestMove(new Game(Fen.Parse(RookTakesKnightIntoWonTable)), Network.Embedded, new SearchLimits(Depth: 4), SearchTablebases.At(new Game(Fen.Parse(RookTakesKnightIntoWonTable)), probing), deadline, reporting: null);
        var completed = new List<SearchResult>();

        new SearchWorker(new TranspositionTable(), threadNumber: 0)
            .FindBestMove(new Game(Fen.Parse(RookTakesKnightIntoWonTable)), Network.Embedded, new SearchLimits(Depth: 1), SearchTablebases.At(new Game(Fen.Parse(RookTakesKnightIntoWonTable)), probing), deadline, TestReports.OnDepthCompleted(completed.Add));

        await Assert.That(helper.TablebaseHits).IsGreaterThan(0);
        await Assert.That(completed[0].TablebaseHits).IsEqualTo(helper.TablebaseHits);
    }

    [Test]
    public async Task FindBestMove_WhenTheRootIsAWonTable_PlaysAWinningMoveAndReportsATablebaseWin()
    {
        var completed = new List<SearchResult>();

        var result = EngineWithTables(KingAndPawnWinsOnlyByKingAdvance).FindBestMove(new SearchLimits(Depth: 4), TestReports.OnDepthCompleted(completed.Add));

        await Assert.That(KingAdvances).Contains(result.BestMove!.Value.ToString());
        await Assert.That(result.Score).IsEqualTo(new Score(Score.TablebaseWin));
        await Assert.That(result.Score.MateIn).IsNull();
        await Assert.That(result.TablebaseHits).IsEqualTo(6);
        await Assert.That(completed.Select(depth => depth.Score).Distinct()).IsEquivalentTo(new[] { new Score(Score.TablebaseWin) });
        await Assert.That(completed.Select(depth => depth.TablebaseHits).Distinct()).IsEquivalentTo(new[] { 6L });
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task FindBestMove_WhenTheRootIsAWonTableAndTheEvaluationIsRandom_PlaysAWinningMove(int networkSeed)
    {
        var engine = RandomEvaluationEngineWithTables(KingAndPawnWinsOnlyByKingAdvance, networkSeed);

        var result = engine.FindBestMove(new SearchLimits(Depth: 3));

        await Assert.That(KingAdvances).Contains(result.BestMove!.Value.ToString());
        await Assert.That(result.Score).IsEqualTo(new Score(Score.TablebaseWin));
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task FindBestMove_WithMultiPvAtAWonRootAndARandomEvaluation_ListsWinningMovesFirst(int networkSeed)
    {
        var engine = RandomEvaluationEngineWithTables(KingAndPawnWinsOnlyByKingAdvance, networkSeed);

        var result = engine.FindBestMove(new SearchLimits(Depth: 3, MultiPv: 6));

        await Assert.That(result.Lines.Take(2).Select(line => line.PrincipalVariation[0].ToString())).IsEquivalentTo(KingAdvances);
        await Assert.That(result.Lines.Select(line => line.Score.Value)).IsEquivalentTo(
            new[] { Score.TablebaseWin, Score.TablebaseWin, 0, 0, 0, 0 },
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task FindBestMove_WithMultiPvBelowTheRootMoveCount_SearchesEachLineAmongTheBestRemainingRank(int networkSeed)
    {
        var engine = RandomEvaluationEngineWithTables(KingAndPawnWinsOnlyByKingAdvance, networkSeed);
        var completed = new List<SearchResult>();

        engine.FindBestMove(new SearchLimits(Depth: 6, MultiPv: 3), TestReports.OnDepthCompleted(completed.Add));

        await Assert.That(completed.Select(result => result.Depth)).IsEquivalentTo(new[] { 1, 2, 3, 4, 5, 6 }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        foreach (var result in completed)
        {
            var firstMoves = result.Lines.Select(line => line.PrincipalVariation[0].ToString()).ToArray();
            await Assert.That(firstMoves.Take(2)).IsEquivalentTo(KingAdvances);
            await Assert.That(KingAndPawnDrawingMoves).Contains(firstMoves[2]);
        }
    }

    [Test]
    public async Task FindBestMove_WhenTheRootIsAWonTableOnFourThreads_ProbesTheRootOnce()
    {
        var engine = EngineWithTables(KingAndPawnWinsOnlyByKingAdvance);
        engine.SetThreadCount(4);

        var result = engine.FindBestMove(new SearchLimits(Depth: 6));

        await Assert.That(KingAdvances).Contains(result.BestMove!.Value.ToString());
        await Assert.That(result.Score).IsEqualTo(new Score(Score.TablebaseWin));
        await Assert.That(result.TablebaseHits).IsEqualTo(6);
    }

    [Test]
    [Arguments("e2e4 e1d2", "e1d2", Score.TablebaseWin)]
    [Arguments("e2e4 e1d1", null, 0)]
    public async Task FindBestMove_WithSearchMovesAtAWonRoot_KeepsTheBestOutcomeAmongThem(string searchMoves, string? expectedBestMove, int expectedScore)
    {
        var engine = EngineWithTables(KingAndPawnWinsOnlyByKingAdvance);
        var allowed = searchMoves.Split(' ');
        var limits = new SearchLimits(Depth: 4, SearchMoves: [.. allowed.Select(move => TestMoves.Find(new Game(Fen.Parse(KingAndPawnWinsOnlyByKingAdvance)), move))]);

        var result = engine.FindBestMove(limits);

        await Assert.That(expectedBestMove is null ? allowed : [expectedBestMove]).Contains(result.BestMove!.Value.ToString());
        await Assert.That(result.Score).IsEqualTo(new Score(expectedScore));
    }

    [Test]
    public async Task FindBestMove_WhenTheRootIsADrawnTable_ReportsADraw()
    {
        var result = EngineWithTables(KingAndPawnDraw).FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.Score).IsEqualTo(new Score(0));
        await Assert.That(result.TablebaseHits).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_WhenTheRootIsALostTable_ReportsATablebaseLossNotAMate()
    {
        var result = EngineWithTables(QueenLoss).FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.Score).IsEqualTo(new Score(-Score.TablebaseWin));
        await Assert.That(result.Score.MateIn).IsNull();
    }

    [Test]
    [Arguments(true, SyzygyWdl.CursedWin, 0)]
    [Arguments(false, SyzygyWdl.Win, Score.TablebaseWin)]
    public async Task FindBestMove_WhenTheWinComesTooLateForTheFiftyMoveRule_IsADrawOnlyUnderTheRule(bool useRule50, SyzygyWdl expectedOutcome, int expectedScore)
    {
        var engine = EngineWithTables(QueenWinTooLateForTheFiftyMoveRule);
        engine.SetSyzygy50MoveRule(useRule50);

        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(RootOutcomes(QueenWinTooLateForTheFiftyMoveRule, useRule50)[result.BestMove!.Value.ToString()]).IsEqualTo(expectedOutcome);
        await Assert.That(result.Score).IsEqualTo(new Score(expectedScore));
    }

    [Test]
    public async Task FindBestMove_WithOnlyWdlTablesAtAWonRoot_KeepsProbingInTheSearch()
    {
        using var directory = new TempDirectory();
        foreach (var file in Directory.GetFiles(ThreePieceTables, "*.rtbw"))
        {
            File.Copy(file, Path.Combine(directory.Path, Path.GetFileName(file)));
        }

        var engine = new VeloceEngine();
        engine.SetSyzygyPath(directory.Path);
        engine.SetPosition(Fen.Parse(KingAndPawnWinsOnlyByKingAdvance));

        var result = engine.FindBestMove(new SearchLimits(Depth: 6));
        engine.SetSyzygyPath(null);

        await Assert.That(KingAdvances).Contains(result.BestMove!.Value.ToString());
        await Assert.That(result.Score).IsEqualTo(new Score(Score.TablebaseWin));
        await Assert.That(result.TablebaseHits).IsGreaterThan(6);
    }

    [Test]
    public async Task At_AfterThePositionRepeated_KeepsOnlyTheFastestWin()
    {
        using var tables = SyzygyTablebases.Load(ThreePieceTables);
        var probing = new SyzygyProbing(tables, VeloceEngine.DefaultSyzygyProbeDepth, VeloceEngine.DefaultSyzygyProbeLimit, UseRule50: true);
        var fresh = new Game(Fen.Parse(PawnPushOrKingMoveWins));
        var repeated = new Game(Fen.Parse(PawnPushOrKingMoveWins));
        foreach (var move in (string[])["e6d6", "e8d8", "d6e6", "d8e8"])
        {
            repeated.MakeUciMove(move);
        }

        var freshBest = BestRankedMoves(SearchTablebases.At(fresh, probing), fresh);
        var repeatedBest = BestRankedMoves(SearchTablebases.At(repeated, probing), repeated);

        await Assert.That(freshBest).Contains("e4e5").And.Contains("e6d6");
        await Assert.That(repeatedBest).IsEquivalentTo(new[] { "e4e5" });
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
        var probing = new SyzygyProbing(tables, VeloceEngine.DefaultSyzygyProbeDepth, VeloceEngine.DefaultSyzygyProbeLimit, useRule50);

        var (score, bound) = probing.ScoreAt(wdl, ply: 5);

        await Assert.That(score).IsEqualTo(expectedScore);
        await Assert.That(bound.ToString()).IsEqualTo(expectedBound);
    }

    private static string[] BestRankedMoves(SearchTablebases tablebases, Game game)
    {
        var moves = new Move[SyzygyTablebases.MaxRootMoves];
        var moveCount = game.WriteLegalMoves(moves);
        tablebases.SortBestFirst(moves.AsSpan(0, moveCount));
        return [.. moves[..tablebases.BestRankCount(moves.AsSpan(0, moveCount))].Select(move => move.ToString())];
    }

    private static Dictionary<string, SyzygyWdl> RootOutcomes(string fen, bool useRule50)
    {
        using var tables = SyzygyTablebases.Load(ThreePieceTables);
        var rootMoves = new SyzygyRootMove[SyzygyTablebases.MaxRootMoves];
        tables.ProbeRoot(new Game(Fen.Parse(fen)), hasRepeated: false, useRule50, rootMoves, out var count);
        return rootMoves[..count].ToDictionary(rootMove => rootMove.Move.ToString(), rootMove => rootMove.Wdl);
    }

    private static VeloceEngine RandomEvaluationEngineWithTables(string fen, int networkSeed)
    {
        var engine = TestNetworks.Engine(TestNetworks.RandomFile(networkSeed));
        engine.SetSyzygyPath(ThreePieceTables);
        engine.SetPosition(Fen.Parse(fen));
        return engine;
    }

    private static VeloceEngine EngineWithTables(string fen)
    {
        var engine = new VeloceEngine();
        engine.SetSyzygyPath(ThreePieceTables);
        engine.SetPosition(Fen.Parse(fen));
        return engine;
    }
}
