using System.Diagnostics;
using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Search;

namespace Veloce.UnitTests;

public class VeloceEngineTests
{
    private const string OnlyMoveInstantDraw = "8/8/8/8/8/8/r1k5/K7 w - - 0 1";
    private const int PawnCentipawns = 100;
    private static readonly TimeBudget.Clock LongClock = new(Soft: TimeSpan.FromMinutes(1), Hard: TimeSpan.FromMinutes(1));

    [Test]
    public async Task FindBestMove_FromStartPosition_ReturnsLegalMove()
    {
        var engine = TestNetworks.MaterialEngine();

        var result = engine.FindBestMove(new SearchLimits(Depth: 8));

        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
        await Assert.That(result.Depth).IsEqualTo(8);
        await Assert.That(result.Nodes).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_WithDepthAboveMaxSearchPly_StopsAtMaxSearchPly()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(OnlyMoveInstantDraw));
        var completedDepths = new List<int>();

        var result = engine.FindBestMove(new SearchLimits(Depth: 200), TestReports.OnDepthCompleted(completed => completedDepths.Add(completed.Depth)));

        await Assert.That(completedDepths.SequenceEqual(Enumerable.Range(1, Negamax.MaxSearchPly))).IsTrue();
        await Assert.That(result.Depth).IsEqualTo(Negamax.MaxSearchPly);
        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1a2");
    }

    [Test]
    public async Task FindBestMove_WithoutLimits_StopsAtMaxSearchPly()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(OnlyMoveInstantDraw));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var result = engine.FindBestMove(new SearchLimits(), cancellationToken: timeout.Token);

        await Assert.That(timeout.IsCancellationRequested).IsFalse();
        await Assert.That(result.Depth).IsEqualTo(Negamax.MaxSearchPly);
        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1a2");
    }

    [Test]
    public async Task FindBestMove_WithMultipleThreadsWithoutLimits_StopsAtMaxSearchPly()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(OnlyMoveInstantDraw));
        engine.SetThreadCount(4);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var result = engine.FindBestMove(new SearchLimits(), cancellationToken: timeout.Token);

        await Assert.That(timeout.IsCancellationRequested).IsFalse();
        await Assert.That(result.Depth).IsEqualTo(Negamax.MaxSearchPly);
        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1a2");
    }

    [Test]
    public async Task NewGame_AfterSearch_ClearsHash()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetHashSize(1);
        engine.FindBestMove(new SearchLimits(Depth: 6));
        var hashFullBeforeNewGame = engine.HashFull;

        engine.NewGame();

        await Assert.That(hashFullBeforeNewGame).IsGreaterThan(0);
        await Assert.That(engine.HashFull).IsEqualTo(0);
    }

    [Test]
    public async Task HashFull_AfterSearchInNewPosition_CountsOnlyThatSearch()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetHashSize(1);
        var firstSearch = engine.FindBestMove(new SearchLimits(Depth: 18));
        engine.SetPosition(Fen.Parse("8/8/4k3/8/8/4K3/4P3/8 w - - 0 1"));

        var secondSearch = engine.FindBestMove(new SearchLimits(Depth: 1));

        await Assert.That(firstSearch.HashFull).IsGreaterThan(20);
        await Assert.That(secondSearch.HashFull).IsLessThanOrEqualTo(1);
    }

    [Test]
    public async Task NewGame_AfterSearches_RepeatsFreshEngineSearch()
    {
        const string middlegame = "r2q1rk1/3n1pb1/pp1p1np1/3Pp2p/2P5/1N2BP2/PP1QB1PP/R4RK1 w - - 1 15";
        var limits = new SearchLimits(Depth: 7);
        var fresh = TestNetworks.Engine(TestNetworks.RandomFile(1));
        fresh.SetPosition(Fen.Parse(middlegame));
        var freshResult = fresh.FindBestMove(limits);

        var reused = TestNetworks.Engine(TestNetworks.RandomFile(1));
        reused.FindBestMove(limits);
        reused.SetPosition(Fen.Parse(middlegame));
        reused.FindBestMove(limits);
        reused.NewGame();
        reused.SetPosition(Fen.Parse(middlegame));
        var reusedResult = reused.FindBestMove(limits);

        await Assert.That(reusedResult.Nodes).IsEqualTo(freshResult.Nodes);
        await Assert.That(reusedResult.BestMove).IsEqualTo(freshResult.BestMove);
        await Assert.That(reusedResult.Score).IsEqualTo(freshResult.Score);
    }

    [Test]
    public async Task LoadNetwork_BetweenSearches_SearchesWithTheNewNetwork()
    {
        var position = Fen.Parse("r2q1rk1/3n1pb1/pp1p1np1/3Pp2p/2P5/1N2BP2/PP1QB1PP/R4RK1 w - - 1 15");
        var limits = new SearchLimits(Depth: 7);
        var secondNetwork = TestNetworks.RandomFile(2);
        var fresh = TestNetworks.Engine(secondNetwork);
        fresh.SetPosition(position);
        var freshResult = fresh.FindBestMove(limits);

        var reused = TestNetworks.Engine(TestNetworks.RandomFile(1));
        reused.SetPosition(position);
        var firstResult = reused.FindBestMove(limits);
        using var file = new TempFile(secondNetwork);
        reused.LoadNetwork(file.Path);
        reused.NewGame();
        reused.SetPosition(position);
        var reusedResult = reused.FindBestMove(limits);

        await Assert.That(firstResult.Score).IsNotEqualTo(freshResult.Score);
        await Assert.That(reusedResult.Nodes).IsEqualTo(freshResult.Nodes);
        await Assert.That(reusedResult.BestMove).IsEqualTo(freshResult.BestMove);
        await Assert.That(reusedResult.Score).IsEqualTo(freshResult.Score);
    }

    [Test]
    public async Task FindBestMove_WhileASearchIsRunning_ThrowsAndLeavesTheEngineUsable()
    {
        var engine = TestNetworks.MaterialEngine();
        var searchFromReport = TestReports.OnDepthCompleted(_ => engine.FindBestMove(new SearchLimits(Depth: 1)));

        await Assert.That(() => engine.FindBestMove(new SearchLimits(Depth: 2), searchFromReport)).Throws<InvalidOperationException>();
        await Assert.That(engine.FindBestMove(new SearchLimits(Depth: 2)).BestMove).IsNotNull();
    }

    [Test]
    public async Task FindBestMove_WhenTheMainSearchThrows_ReturnsOnlyAfterEveryHelperStops()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetThreadCount(2);
        var mainThread = 0;
        using var helperBlocked = new ManualResetEventSlim();
        using var releaseHelper = new ManualResetEventSlim();
        var searchMoves = new MovesThatBlockAHelper(() =>
        {
            if (Environment.CurrentManagedThreadId != Volatile.Read(ref mainThread) && !helperBlocked.IsSet)
            {
                helperBlocked.Set();
                releaseHelper.Wait(TimeSpan.FromSeconds(10));
            }
        });
        var failingReport = TestReports.OnDepthCompleted(_ =>
        {
            helperBlocked.Wait(TimeSpan.FromSeconds(10));
            throw new InvalidOperationException("report failed");
        });

        var search = Task.Run(() =>
        {
            Volatile.Write(ref mainThread, Environment.CurrentManagedThreadId);
            return engine.FindBestMove(new SearchLimits(Depth: 2, SearchMoves: searchMoves), failingReport);
        });
        var returnedWhileHelperRan = await Task.WhenAny(search, Task.Delay(250)) == search;
        releaseHelper.Set();

        await Assert.That(returnedWhileHelperRan).IsFalse();
        await Assert.That(async () => await search).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task FindBestMove_FromFen_ReturnsLegalMove()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("r2q1rk1/3n1pb1/pp1p1np1/3Pp2p/2P5/1N2BP2/PP1QB1PP/R4RK1 w - - 1 15"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 8));

        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
    }

    [Test]
    public async Task FindBestMove_WhenQueenCanBeCaptured_SelectsCapture()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("q3k3/8/8/8/8/8/8/R3K3 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 1));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1a8");
        await Assert.That(result.Score.Value).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_WithSearchMoves_ReturnsListedMoveOverWinningCapture()
    {
        var position = Fen.Parse("q3k3/8/8/8/8/8/8/R3K3 w - - 0 1");
        var quietKingMove = TestMoves.Find(new Game(position), "e1e2");
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(position);

        var result = engine.FindBestMove(new SearchLimits(Depth: 1, SearchMoves: [quietKingMove]));

        await Assert.That(result.BestMove).IsEqualTo(quietKingMove);
    }

    [Test]
    public async Task FindBestMove_WithSearchMovesFromAnotherPosition_SearchesAllMoves()
    {
        var staleMove = TestMoves.Find(new Game(Fen.Parse("q3k3/8/8/8/8/8/8/R3K3 w - - 0 1")), "a1a8");
        var unrestricted = TestNetworks.MaterialEngine().FindBestMove(new SearchLimits(Depth: 3));

        var result = TestNetworks.MaterialEngine().FindBestMove(new SearchLimits(Depth: 3, SearchMoves: [staleMove]));

        await Assert.That(result.BestMove).IsEqualTo(unrestricted.BestMove);
        await Assert.That(result.Score).IsEqualTo(unrestricted.Score);
    }

    [Test]
    public async Task FindBestMove_AfterRestrictedSearch_AvoidsTransposingIntoMate()
    {
        var position = Fen.Parse("6k1/5ppp/8/3n4/8/8/8/1R2K3 w - - 0 2");
        var quietKingMove = TestMoves.Find(new Game(position), "e1e2");
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(position);
        engine.FindBestMove(new SearchLimits(Depth: 1, SearchMoves: [quietKingMove]));

        engine.SetPosition(Fen.Parse("6k1/5ppp/1n6/3Q4/8/8/8/1R2K3 b - - 0 1"));
        var result = engine.FindBestMove(new SearchLimits(Depth: 2));

        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(result.BestMove?.ToString()).IsNotEqualTo("b6d5");
    }

    [Test]
    public async Task FindBestMove_WhenCaptureLosesQueen_AvoidsCaptureAfterQuiescence()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("rk6/8/8/8/8/8/8/Q3K3 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 1));

        await Assert.That(result.BestMove?.ToString()).IsNotEqualTo("a1a8");
    }

    [Test]
    public async Task FindBestMove_WhenMateInOneIsAvailable_ScoresMateInOne()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("6k1/5ppp/8/8/8/8/8/R5K1 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 1));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1a8");
        await Assert.That(result.Score.MateIn).IsEqualTo(1);
    }

    [Test]
    public async Task FindBestMove_WhenMaterialDownWithSmotheredMate_ScoresMateInTwo()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("2r2r1k/6pp/1q5N/8/2Q5/8/8/K7 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 3));

        await Assert.That(result.Score.MateIn).IsEqualTo(2);
        await Assert.That(result.BestMove?.ToString()).IsEqualTo("c4g8");
    }

    [Test]
    public async Task FindBestMove_WhenSearchedFarBeyondShortestMate_StillScoresShortestMate()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("2r2r1k/6pp/1q5N/8/2Q5/8/8/K7 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 10));

        await Assert.That(result.Depth).IsEqualTo(10);
        await Assert.That(result.Score.MateIn).IsEqualTo(2);
        await Assert.That(result.BestMove?.ToString()).IsEqualTo("c4g8");
    }

    [Test]
    public async Task FindBestMove_WhenQuietCheckSetsUpMate_ScoresMateInThree()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("3k4/8/8/K7/2R5/8/4R3/8 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a5b6");
        await Assert.That(result.Score.MateIn).IsEqualTo(3);
    }

    [Test]
    public async Task FindBestMove_WhenRootCheckStartsSmotheredMate_ScoresMateInThreeAtDepthThree()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("5rk1/5Npp/8/8/8/1Q6/8/K7 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 3));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("f7h6");
        await Assert.That(result.Score.MateIn).IsEqualTo(3);
    }

    [Test]
    public async Task FindBestMove_WhenKnightAndQueenCanForceMate_ScoresMateInFour()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("1K3Q2/8/8/3N4/6p1/8/8/6k1 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.Score.MateIn).IsEqualTo(4);
    }

    [Test]
    public async Task FindBestMove_WhenKnightJumpWinsMaterial_FindsItWithinThreeMillionNodes()
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse("3rr1k1/pp3pp1/1qn2np1/8/3p4/PP1R1P2/2P1NQPP/R1B3K1 b - - 0 1"));
        using var knightJumpFound = new CancellationTokenSource();

        var result = engine.FindBestMove(new SearchLimits(Nodes: 3_000_000), TestReports.OnDepthCompleted(completed =>
        {
            if (completed.BestMove?.ToString() == "c6e5" && completed.Score.Value > 200)
            {
                knightJumpFound.Cancel();
            }
        }), cancellationToken: knightJumpFound.Token);

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("c6e5");
        await Assert.That(result.Score.Value).IsGreaterThan(200);
    }

    [Arguments(1)]
    [Arguments(2)]
    [Test]
    public async Task FindBestMove_WhenCaptureStalemates_AvoidsCapture(int depth)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("7k/8/6n1/8/8/8/6Q1/1K6 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: depth));

        await Assert.That(result.BestMove?.ToString()).IsNotEqualTo("g2g6");
        await Assert.That(result.Score.Value).IsGreaterThan(0);
    }

    [Test]
    public async Task FindBestMove_WhenLosingKingCanStalemateWinningPawnSide_ScoresDraw()
    {
        var position = Fen.Parse("K7/P2k4/8/8/8/8/8/8 b - - 0 1");
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(position);

        var result = engine.FindBestMove(new SearchLimits(Depth: 1));

        var game = new Game(position);
        game.MakeMove(result.BestMove!.Value);
        await Assert.That(game.GetPositionStatus().IsStalemate).IsTrue();
        await Assert.That(result.Score.Value).IsEqualTo(0);
    }

    [Test]
    public async Task FindBestMove_WhenEnemyPawnCannotBeStopped_ScoresDisadvantage()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("4k2N/8/8/3K4/8/2p5/8/8 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.Score.Value).IsLessThan(0);
    }

    [Arguments("4k1n1/8/8/8/8/8/8/1N2K3 w - - 0 1", "b1d2 g8f6 d2b1 f6g8")]
    [Arguments("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1", "g1f3 g8f6 f3g1 f6g8")]
    [Test]
    public async Task FindBestMove_WhenCurrentPositionIsDrawnByRepetition_ReturnsLegalMove(string fen, string cycle)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(fen));
        var moves = cycle.Split(' ');
        for (var repetition = 0; repetition < 2; repetition++)
        {
            foreach (var move in moves)
            {
                await Assert.That(engine.TryMakeUciMove(move)).IsTrue();
            }
        }

        var result = engine.FindBestMove(new SearchLimits(Depth: 1));

        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
    }

    [Test]
    public async Task FindBestMove_WhenPerpetualCheckRepeatsInSearch_ScoresDraw()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("7k/q2QN1p1/8/7P/r7/r7/8/1K6 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(result.Score.Value).IsEqualTo(0);
    }

    [Arguments("4k2r/8/8/8/8/8/8/R3K3 w - - 100 51")]
    [Arguments("4k2r/8/8/8/8/8/8/R3K3 w - - 150 76")]
    [Arguments("4k3/8/8/8/8/8/8/4K3 w - - 0 1")]
    [Arguments("4k3/8/8/8/8/8/3b4/2B1K3 w - - 0 1")]
    [Test]
    public async Task FindBestMove_WhenEveryLegalMoveLeadsToDraw_ReturnsLegalMoveAndScoresDraw(string fen)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(fen));

        var result = engine.FindBestMove(new SearchLimits(Depth: 1));

        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
        await Assert.That(result.Score.Value).IsEqualTo(0);
    }

    [Test]
    public async Task FindBestMove_AtFiftyMoveThreshold_SelectsWinningCapture()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("4k3/8/8/8/8/8/r7/R3K3 w - - 100 51"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 6));

        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1a2");
        await Assert.That(result.Score.Value).IsGreaterThan(0);
        await Assert.That(result.Depth).IsEqualTo(6);
    }

    [Test]
    public async Task FindBestMove_WithSearchMovesOnDrawnRoot_ReturnsListedMove()
    {
        var position = Fen.Parse("4k3/8/8/8/8/8/r7/R3K3 w - - 100 51");
        var quietKingMove = TestMoves.Find(new Game(position), "e1f1");
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(position);

        var result = engine.FindBestMove(new SearchLimits(Depth: 2, SearchMoves: [quietKingMove]));

        await Assert.That(result.BestMove).IsEqualTo(quietKingMove);
    }

    [Arguments(0, 1)]
    [Arguments(100, 51)]
    [Test]
    public async Task FindBestMove_WhenStalemated_ReturnsNoMoveAndScoresDraw(int halfmoveClock, int fullmoveNumber)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse($"k7/8/1Q6/8/8/8/8/7K b - - {halfmoveClock} {fullmoveNumber}"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 1));

        await Assert.That(result.BestMove.HasValue).IsFalse();
        await Assert.That(result.Score.Value).IsEqualTo(0);
    }

    [Arguments(100)]
    [Arguments(150)]
    [Test]
    public async Task FindBestMove_WhenCheckmatedAtMoveCountThreshold_ScoresLoss(int halfmoveClock)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse($"7k/6Q1/6K1/8/8/8/8/8 b - - {halfmoveClock} 76"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 1));

        await Assert.That(result.BestMove.HasValue).IsFalse();
        await Assert.That(result.Score.Value).IsLessThan(0);
    }

    [Test]
    public async Task FindBestMove_WithMoveTime_ReturnsLegalMove()
    {
        var jitWarmUpEngine = TestNetworks.MaterialEngine();
        jitWarmUpEngine.FindBestMove(new SearchLimits(Depth: 1));
        var engine = TestNetworks.MaterialEngine();

        var result = engine.FindBestMove(new SearchLimits(Time: new TimeBudget.Fixed(TimeSpan.FromMilliseconds(100))));

        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
        await Assert.That(result.Depth).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task FindBestMove_WhenNodeLimitInterruptsDepthAfterNewBestMove_ReturnsNewBestMove()
    {
        const string fen = "r4rk1/1pp1qppp/p1np1n2/2b1p1B1/2B1P1b1/P1NP1N2/1PP1QPPP/R4RK1 w - - 0 10";
        var (lastCompleted, newBestMove) = FirstIterationWhere(fen, (previous, next) => next.BestMove != previous.BestMove);
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(fen));

        var result = engine.FindBestMove(new SearchLimits(Nodes: newBestMove.Nodes));

        await Assert.That(result.Depth).IsEqualTo(lastCompleted.Depth);
        await Assert.That(result.BestMove).IsEqualTo(newBestMove.BestMove);
    }

    [Test]
    public async Task FindBestMove_WhenNodeLimitInterruptsAspirationFailHigh_ReturnsLowerBound()
    {
        const string fen = "7k/3r1r2/8/8/4N3/8/8/R3R2K w - - 0 1";
        var (lastCompleted, failHigh) = FirstIterationWhere(fen, (previous, next) => next.Score.Value - previous.Score.Value >= PawnCentipawns);
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(fen));
        var completed = new List<SearchResult>();

        var result = engine.FindBestMove(new SearchLimits(Nodes: failHigh.Nodes), TestReports.OnDepthCompleted(completed.Add));

        await Assert.That(result.Depth).IsEqualTo(lastCompleted.Depth);
        await Assert.That(result.BestMove).IsEqualTo(failHigh.BestMove);
        await Assert.That(result.Score.Bound).IsEqualTo(ScoreBound.Lower);
        await Assert.That(result.Score.Value).IsGreaterThan(lastCompleted.Score.Value).And.IsLessThanOrEqualTo(failHigh.Score.Value);
        foreach (var depthResult in completed)
        {
            await Assert.That(depthResult.Score.Bound).IsEqualTo(ScoreBound.Exact);
        }
    }

    [Test]
    public async Task FindBestMove_WhenNodeLimitInterruptsAspirationReSearch_KeepsFailHighMove()
    {
        const string fen = "7k/3r1r2/8/8/4N3/8/8/R3R2K w - - 0 1";
        const int samples = 64;
        var (lastCompleted, failHigh) = FirstIterationWhere(fen, (previous, next) => next.Score.Value - previous.Score.Value >= PawnCentipawns);
        var lowerBounds = Enumerable.Range(1, samples)
            .Select(i => lastCompleted.Nodes + (failHigh.Nodes - lastCompleted.Nodes) * i / (samples + 1))
            .Select(nodes =>
            {
                var engine = TestNetworks.MaterialEngine();
                engine.SetPosition(Fen.Parse(fen));
                return engine.FindBestMove(new SearchLimits(Nodes: nodes));
            })
            .Where(result => result.Score.Bound == ScoreBound.Lower)
            .ToList();

        foreach (var (smaller, larger) in lowerBounds.Zip(lowerBounds.Skip(1)))
        {
            await Assert.That(larger.Score.Value).IsGreaterThanOrEqualTo(smaller.Score.Value);
        }

        await Assert.That(lowerBounds[^1].BestMove).IsEqualTo(failHigh.BestMove);
        foreach (var result in lowerBounds.SkipWhile(result => result.BestMove != failHigh.BestMove))
        {
            await Assert.That(result.BestMove).IsEqualTo(failHigh.BestMove);
        }
    }

    [Test]
    public async Task FindBestMove_WhenDepthCompletionCallbackCancels_KeepsExactScore()
    {
        var engine = TestNetworks.MaterialEngine();
        using var cancellation = new CancellationTokenSource();

        var result = engine.FindBestMove(new SearchLimits(Depth: 3), TestReports.OnDepthCompleted(completed =>
        {
            if (completed.Depth == 1)
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }
        }), cancellationToken: cancellation.Token);

        await Assert.That(result.Depth).IsEqualTo(1);
        await Assert.That(result.Score.Bound).IsEqualTo(ScoreBound.Exact);
    }

    [Test]
    public async Task FindBestMove_WithMoveTimeAboveTimerMax_ReturnsLegalMove()
    {
        var engine = TestNetworks.MaterialEngine();

        var result = engine.FindBestMove(new SearchLimits(Time: new TimeBudget.Fixed(TimeSpan.MaxValue), Nodes: 2_000));

        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
    }

    [Test]
    public async Task FindBestMove_WithNegativeMoveTime_ReturnsLegalMove()
    {
        var engine = TestNetworks.MaterialEngine();

        var result = engine.FindBestMove(new SearchLimits(Time: new TimeBudget.Fixed(TimeSpan.FromMilliseconds(-5)), Depth: 1));

        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
    }

    [Test]
    public async Task FindBestMove_WithInfiniteMoveTime_CompletesRequestedDepth()
    {
        var engine = TestNetworks.MaterialEngine();

        var result = engine.FindBestMove(new SearchLimits(Time: new TimeBudget.Fixed(Timeout.InfiniteTimeSpan), Depth: 1));

        await Assert.That(result.Depth).IsEqualTo(1);
        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
    }

    [Test]
    public async Task FindBestMove_WithElapsedSoftLimit_CompletesOnlyFirstDepth()
    {
        var engine = TestNetworks.MaterialEngine();
        var budget = new TimeBudget.Clock(Soft: TimeSpan.Zero, Hard: TimeSpan.FromMinutes(1));

        var result = engine.FindBestMove(new SearchLimits(Depth: 4, Time: budget));

        await Assert.That(result.Depth).IsEqualTo(1);
        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
    }

    [Test]
    [Arguments(1, null, null)]
    [Arguments(1, 10, null)]
    [Arguments(1, null, 5_000L)]
    [Arguments(4, null, null)]
    public async Task FindBestMove_OnClockWithOnlyMove_CompletesOnlyDepthOne(int threads, int? depth, long? nodes)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(OnlyMoveInstantDraw));
        engine.SetThreadCount(threads);
        var completedDepths = new List<int>();

        var result = engine.FindBestMove(new SearchLimits(Depth: depth, Time: LongClock, Nodes: nodes), TestReports.OnDepthCompleted(completed => completedDepths.Add(completed.Depth)));

        await Assert.That(completedDepths).IsEquivalentTo(new[] { 1 });
        await Assert.That(result.Depth).IsEqualTo(1);
        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1a2");
    }

    [Test]
    public async Task FindBestMove_WithFixedTimeOnOnlyMove_SearchesPastDepthOne()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(OnlyMoveInstantDraw));

        var result = engine.FindBestMove(new SearchLimits(Depth: 3, Time: new TimeBudget.Fixed(TimeSpan.FromMinutes(1))));

        await Assert.That(result.Depth).IsEqualTo(3);
    }

    [Test]
    public async Task FindBestMove_OnClockWithOneSearchMoveOnMultiMoveRoot_SearchesPastDepthOne()
    {
        var searchMove = TestMoves.Find(new Game(), "e2e4");
        var engine = TestNetworks.MaterialEngine();

        var result = engine.FindBestMove(new SearchLimits(Depth: 3, Time: LongClock, SearchMoves: [searchMove]));

        await Assert.That(result.Depth).IsEqualTo(3);
        await Assert.That(result.BestMove).IsEqualTo(searchMove);
    }

    [Test]
    public async Task FindBestMove_WithMateLimit_StopsAtMateInOne()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("6k1/5ppp/8/8/8/8/8/R5K1 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 6, Mate: 1));

        await Assert.That(result.Depth).IsEqualTo(1);
        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1a8");
        await Assert.That(result.Score.MateIn).IsEqualTo(1);
    }

    [Test]
    public async Task FindBestMove_WhenMateExceedsLimit_CompletesRequestedDepth()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("2r2r1k/6pp/1q5N/8/2Q5/8/8/K7 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 5, Mate: 1));

        await Assert.That(result.Depth).IsEqualTo(5);
        await Assert.That(result.Score.MateIn).IsEqualTo(2);
    }

    [Test]
    public async Task FindBestMove_WithMateLimit_StopsAtMateInTwo()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("2r2r1k/6pp/1q5N/8/2Q5/8/8/K7 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 5, Mate: 2));

        await Assert.That(result.Depth).IsLessThan(5);
        await Assert.That(result.Score.MateIn).IsEqualTo(2);
    }

    [Test]
    public async Task FindBestMove_WithMateLimit_WhenOpponentCanMate_CompletesRequestedDepth()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("7k/8/6K1/8/8/8/8/1Q6 b - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 4, Mate: 1));

        await Assert.That(result.Depth).IsEqualTo(4);
        await Assert.That(result.Score.MateIn).IsEqualTo(-1);
    }

    [Test]
    public async Task FindBestMove_WithMultipleThreadsAndElapsedSoftLimit_ReturnsBeforeHardLimit()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetThreadCount(4);
        var budget = new TimeBudget.Clock(Soft: TimeSpan.Zero, Hard: TimeSpan.FromMinutes(1));

        var start = Stopwatch.GetTimestamp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(11));
        var result = engine.FindBestMove(new SearchLimits(Time: budget), cancellationToken: timeout.Token);
        var elapsed = Stopwatch.GetElapsedTime(start);

        await Assert.That(elapsed).IsLessThan(TimeSpan.FromSeconds(10));
        await Assert.That(result.Depth).IsGreaterThanOrEqualTo(1);
        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
    }

    [Test]
    public async Task FindBestMove_OnFourThreadsWithNodeLimit_StopsTheSharedTotalNearTheLimit()
    {
        const long nodeLimit = 20_000;
        var engine = TestNetworks.MaterialEngine();
        engine.SetThreadCount(4);

        var result = engine.FindBestMove(new SearchLimits(Nodes: nodeLimit));

        await Assert.That(result.Nodes).IsGreaterThanOrEqualTo(nodeLimit);
        await Assert.That(result.Nodes).IsLessThan(nodeLimit + 4 * SearchDeadline.NodeCheckInterval);
    }

    [Test]
    public async Task FindBestMove_WithMultipleThreadsAndFixedTime_ReturnsLegalMove()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetThreadCount(4);
        var budget = new TimeBudget.Fixed(TimeSpan.FromMilliseconds(200));

        var start = Stopwatch.GetTimestamp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var result = engine.FindBestMove(new SearchLimits(Time: budget), cancellationToken: timeout.Token);
        var elapsed = Stopwatch.GetElapsedTime(start);

        await Assert.That(elapsed).IsLessThan(TimeSpan.FromSeconds(5));
        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
    }

    [Test]
    [Arguments(1)]
    [Arguments(4)]
    public async Task Ponder_WithExpiredClockBeforePonderHit_KeepsSearchingUntilPonderHit(int threads)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetThreadCount(threads);
        var budget = new TimeBudget.Clock(Soft: TimeSpan.FromMilliseconds(1), Hard: TimeSpan.FromMilliseconds(1));
        using var ponderHit = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var pondering = Task.Run(() => engine.Ponder(new SearchLimits(Time: budget), ponderHit.Token, cancellationToken: timeout.Token));
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        var searchingPastTheBudget = !pondering.IsCompleted;
        ponderHit.Cancel();
        var result = await pondering;

        await Assert.That(searchingPastTheBudget).IsTrue();
        await Assert.That(timeout.IsCancellationRequested).IsFalse();
        await Assert.That(result.Depth).IsGreaterThan(1);
    }

    [Test]
    public async Task Ponder_AfterPonderHit_CountsPonderTimeTowardBudget()
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1"));
        engine.FindBestMove(new SearchLimits(Depth: 1));
        var budget = new TimeBudget.Fixed(TimeSpan.FromMilliseconds(500));
        using var ponderHit = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var pondering = Task.Run(() => engine.Ponder(new SearchLimits(Time: budget), ponderHit.Token, cancellationToken: timeout.Token));
        await Task.Delay(TimeSpan.FromMilliseconds(600));
        var stillPondering = !pondering.IsCompleted;
        var ponderHitAt = Stopwatch.GetTimestamp();
        ponderHit.Cancel();
        var result = await pondering;
        var searchedAfterPonderHit = Stopwatch.GetElapsedTime(ponderHitAt);

        await Assert.That(stillPondering).IsTrue();
        await Assert.That(timeout.IsCancellationRequested).IsFalse();
        await Assert.That(result.Depth).IsLessThan(Negamax.MaxSearchPly);
        await Assert.That(searchedAfterPonderHit).IsLessThan(budget.Time);
    }

    [Test]
    public async Task Ponder_WhenPonderHitArrivedBeforeTheSearch_CountsTheBudgetFromTheStart()
    {
        var engine = TestNetworks.MaterialEngine();
        var budget = new TimeBudget.Clock(Soft: TimeSpan.Zero, Hard: TimeSpan.FromMinutes(1));
        using var ponderHit = new CancellationTokenSource();
        ponderHit.Cancel();

        var result = engine.Ponder(new SearchLimits(Depth: 4, Time: budget), ponderHit.Token);

        await Assert.That(result.Depth).IsEqualTo(1);
    }

    [Test]
    public async Task FindBestMove_WhenPositionSearchedAgain_UsesTranspositionTable()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("r2q1rk1/3n1pb1/pp1p1np1/3Pp2p/2P5/1N2BP2/PP1QB1PP/R4RK1 w - - 1 15"));

        var first = engine.FindBestMove(new SearchLimits(Depth: 3));
        var second = engine.FindBestMove(new SearchLimits(Depth: 3));

        await Assert.That(second.BestMove).IsEqualTo(first.BestMove);
        await Assert.That(second.Nodes).IsLessThan(first.Nodes);
    }

    [Test]
    public async Task FindBestMove_WhenPositionRepeatsWithDifferentHalfmoveClock_UsesTranspositionTable()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("4k3/8/8/8/8/8/8/R3K3 w - - 0 1"));
        var first = engine.FindBestMove(new SearchLimits(Depth: 4));

        engine.SetPosition(Fen.Parse("4k3/8/8/8/8/8/8/R3K3 w - - 5 4"));
        var second = engine.FindBestMove(new SearchLimits(Depth: 4));

        await Assert.That(second.Nodes).IsLessThan(first.Nodes);
    }

    [Test]
    public async Task FindBestMove_NearFiftyMoveLimitAfterLowClockSearch_ScoresDraw()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("8/8/8/3k4/8/8/8/Q3K3 w - - 0 1"));
        var lowClock = engine.FindBestMove(new SearchLimits(Depth: 4));

        engine.SetPosition(Fen.Parse("8/8/8/3k4/8/8/8/Q3K3 w - - 98 50"));
        var nearLimit = engine.FindBestMove(new SearchLimits(Depth: 3));

        await Assert.That(lowClock.Score.Value).IsGreaterThan(0);
        await Assert.That(nearLimit.Score.Value).IsEqualTo(0);
    }

    [Test]
    public async Task FindBestMove_WithMultipleThreads_ReturnsLegalMoveWithoutMutatingPosition()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetThreadCount(2);
        var legalMovesBefore = CountLegalMoves(engine);

        var result = engine.FindBestMove(new SearchLimits(Depth: 2));

        await Assert.That(result.BestMove.HasValue).IsTrue();
        await Assert.That(IsLegal(engine, result.BestMove!.Value)).IsTrue();
        await Assert.That(CountLegalMoves(engine)).IsEqualTo(legalMovesBefore);
    }

    [Test]
    public async Task FindBestMove_WithMultiPv_RanksQueenCaptureAboveOtherLines()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("q3k3/8/8/8/8/8/8/R3K3 w - - 0 1"));

        var result = engine.FindBestMove(new SearchLimits(Depth: 3, MultiPv: 3));

        await Assert.That(result.Lines.Length).IsEqualTo(3);
        await Assert.That(result.BestMove?.ToString()).IsEqualTo("a1a8");
        await Assert.That(result.Lines.Select(line => line.PrincipalVariation[0]).Distinct().Count()).IsEqualTo(3);
        await Assert.That(result.Lines[0].Score.Value).IsGreaterThan(result.Lines[1].Score.Value);
        await Assert.That(result.Lines[1].Score.Value).IsGreaterThanOrEqualTo(result.Lines[2].Score.Value);
    }

    [Test]
    public async Task FindBestMove_WithMoreLinesThanSearchMoves_ReturnsOneLinePerSearchMove()
    {
        var game = new Game();
        Move[] searchMoves = [TestMoves.Find(game, "h2h3"), TestMoves.Find(game, "a2a3")];
        var engine = TestNetworks.MaterialEngine();

        var result = engine.FindBestMove(new SearchLimits(Depth: 4, SearchMoves: searchMoves, MultiPv: 3));

        await Assert.That(result.Lines.Select(line => line.PrincipalVariation[0])).IsEquivalentTo(searchMoves);
    }

    [Test]
    public async Task FindBestMove_WhenNodeLimitInterruptsMultiPvDepth_ReturnsDistinctLinesBestFirst()
    {
        const string fen = "r4rk1/1pp1qppp/p1np1n2/2b1p1B1/2B1P1b1/P1NP1N2/1PP1QPPP/R4RK1 w - - 0 10";
        const int lineCount = 4;
        const int samples = 48;
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(fen));
        var full = engine.FindBestMove(new SearchLimits(Depth: 6, MultiPv: lineCount));
        var interrupted = Enumerable.Range(1, samples)
            .Select(i =>
            {
                var sampled = TestNetworks.MaterialEngine();
                sampled.SetPosition(Fen.Parse(fen));
                return sampled.FindBestMove(new SearchLimits(Nodes: full.Nodes * i / (samples + 1), MultiPv: lineCount));
            })
            .ToList();

        await Assert.That(interrupted.Any(result => result.Lines.Length is > 1 and < lineCount)).IsTrue();
        foreach (var result in interrupted)
        {
            var firstMoves = result.Lines.Select(line => line.PrincipalVariation[0]).ToArray();
            await Assert.That(firstMoves.Length).IsGreaterThanOrEqualTo(1).And.IsLessThanOrEqualTo(lineCount);
            await Assert.That(firstMoves.Distinct().Count()).IsEqualTo(firstMoves.Length);
            await Assert.That(result.BestMove).IsEqualTo(firstMoves[0]);
            foreach (var (better, worse) in result.Lines.Zip(result.Lines.Skip(1)))
            {
                await Assert.That(better.Score.Value).IsGreaterThanOrEqualTo(worse.Score.Value);
            }
        }
    }

    [Test]
    public async Task FindBestMove_WithMultipleThreadsAndMultiPv_ReturnsDistinctLines()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetThreadCount(4);

        var result = engine.FindBestMove(new SearchLimits(Depth: 6, MultiPv: 3));

        await Assert.That(result.Lines.Select(line => line.PrincipalVariation[0]).Distinct().Count()).IsEqualTo(3);
    }

    [Arguments(0, 1)]
    [Arguments(1, 20)]
    [Arguments(2, 400)]
    [Arguments(3, 8902)]
    [Test]
    public async Task Perft_FromStartPosition_ReturnsKnownNodeCount(int depth, long expectedNodes)
    {
        var engine = TestNetworks.MaterialEngine();

        var nodes = engine.Perft(depth);

        await Assert.That(nodes).IsEqualTo(expectedNodes);
    }

    [Test]
    public async Task Perft_ReportsRootMoveCounts()
    {
        var engine = TestNetworks.MaterialEngine();
        var rootCounts = new Dictionary<string, long>();

        var nodes = engine.Perft(2, (move, moveNodes) => rootCounts.Add(move.ToString(), moveNodes));

        await Assert.That(nodes).IsEqualTo(400);
        await Assert.That(rootCounts).ContainsKey("e2e4");
        await Assert.That(rootCounts["e2e4"]).IsEqualTo(20);
    }

    [Test]
    public async Task Perft_WhenCheckedByDoublePushedPawn_NonCaptureOntoEnPassantSquareIsNotAnEvasion()
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse("8/4k3/1R6/4Pp2/4K3/8/5r2/8 w - f6 0 119"));
        var rootMoves = new List<string>();

        var nodes = engine.Perft(1, (move, _) => rootMoves.Add(move.ToString()));

        await Assert.That(nodes).IsEqualTo(5);
        await Assert.That(rootMoves).DoesNotContain("b6f6");
        await Assert.That(rootMoves).IsEquivalentTo(["e5f6", "e4d3", "e4e3", "e4d4", "e4d5"]);
    }

    [Test]
    public async Task Bench_RunTwice_ReturnsSameNodes()
    {
        var first = VeloceEngine.Bench(4);
        var second = VeloceEngine.Bench(4);

        await Assert.That(first.Nodes).IsGreaterThan(0);
        await Assert.That(second.Nodes).IsEqualTo(first.Nodes);
    }

    private static (SearchResult Previous, SearchResult Iteration) FirstIterationWhere(string fen, Func<SearchResult, SearchResult, bool> matches)
    {
        var engine = TestNetworks.MaterialEngine();
        engine.SetPosition(Fen.Parse(fen));
        var completed = new List<SearchResult>();
        using var found = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        engine.FindBestMove(new SearchLimits(), TestReports.OnDepthCompleted(result =>
        {
            completed.Add(result);
            if (completed.Count > 1 && matches(completed[^2], result))
            {
                found.Cancel();
            }
        }), cancellationToken: found.Token);

        return completed.Zip(completed.Skip(1)).First(pair => matches(pair.First, pair.Second));
    }

    private static bool IsLegal(VeloceEngine engine, Move move)
    {
        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        var count = engine.WriteLegalMoves(moves);

        for (var i = 0; i < count; i++)
        {
            if (moves[i] == move) return true;
        }

        return false;
    }

    private static int CountLegalMoves(VeloceEngine engine)
    {
        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
        return engine.WriteLegalMoves(moves);
    }

    private sealed class MovesThatBlockAHelper(Action onRead) : IReadOnlyList<Move>
    {
        public int Count => 0;

        public Move this[int index] => throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<Move> GetEnumerator()
        {
            onRead();
            return Enumerable.Empty<Move>().GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
