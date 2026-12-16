using System.Diagnostics;
using System.Globalization;
using ChessLite.Movement;
using ChessLite.Parsing;
using Veloce.Engine;
using Veloce.Uci;
using Veloce.Uci.Commands;

namespace Veloce.UnitTests;

public class GoCommandTests
{
    private const string WhiteToMove = "4k3/8/8/8/8/8/8/4K3 w - - 0 1";
    private const string BlackToMove = "4k3/8/8/8/8/8/8/4K3 b - - 0 1";
    private const string OnlyMove = "R6k/8/5K2/8/8/8/8/8 b - - 0 1";

    [Test]
    [Arguments(WhiteToMove, "go", null, null, null, 0L, null, null)]
    [Arguments(WhiteToMove, "go depth 5 nodes 300", 5, null, null, 0L, null, 300L)]
    [Arguments(WhiteToMove, "go depth 0", 1, null, null, 0L, null, null)]
    [Arguments(WhiteToMove, "go movetime 250", null, 250L, null, 0L, null, null)]
    [Arguments(WhiteToMove, "go movetime 250 depth 4 nodes 900", 4, 250L, null, 0L, null, 900L)]
    [Arguments(WhiteToMove, "go wtime 8000 movestogo 4", null, null, 8_000L, 0L, 4, null)]
    [Arguments(WhiteToMove, "go wtime 8000 movestogo 4 movetime 1900", null, 1_900L, null, 0L, null, null)]
    [Arguments(WhiteToMove, "go wtime 60000 btime 30000 winc 1000 binc 500", null, null, 60_000L, 1_000L, null, null)]
    [Arguments(BlackToMove, "go wtime 60000 btime 30000 winc 1000 binc 500", null, null, 30_000L, 500L, null, null)]
    [Arguments(WhiteToMove, "go wtime 10000 btime 10000 movestogo 5 depth 6", 6, null, 10_000L, 0L, 5, null)]
    [Arguments(WhiteToMove, "go wtime 3000000000 btime 3000000000", null, null, 3_000_000_000L, 0L, null, null)]
    [Arguments(WhiteToMove, "go movetime 9223372036854775807", null, long.MaxValue, null, 0L, null, null)]
    [Arguments(WhiteToMove, "go wtime 9223372036854775807 winc 9223372036854775807 movestogo 1", null, null, long.MaxValue, long.MaxValue, 1, null)]
    [Arguments(WhiteToMove, "go wtime 0 btime 60000", null, null, 0L, 0L, null, null)]
    [Arguments(WhiteToMove, "go btime 60000", null, null, null, 0L, null, null)]
    [Arguments(WhiteToMove, "go nodes 300", null, null, null, 0L, null, 300L)]
    [Arguments(WhiteToMove, "go perft invalid depth 2", 2, null, null, 0L, null, null)]
    [Arguments(WhiteToMove, "go infinite nodes 400", null, null, null, 0L, null, 400L)]
    [Arguments(BlackToMove, "go wtime 60000", null, null, null, 0L, null, null)]
    [Arguments(WhiteToMove, "go infinite", null, null, null, 0L, null, null)]
    [Arguments(WhiteToMove, "go depth 200", 200, null, null, 0L, null, null)]
    public async Task Go_PassesLimitsToSearch(string fen, string command, int? depth, long? moveTime, long? clockRemaining, long clockIncrement, int? movesToGo, long? nodes)
    {
        TimeBudget? time = moveTime is { } fixedMilliseconds
            ? TimeBudget.Fixed.FromMilliseconds(fixedMilliseconds)
            : clockRemaining is { } remaining ? TimeBudget.Clock.Allocate(remaining, clockIncrement, movesToGo, 0) : null;

        var searched = await RunGo(fen, command);

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(depth, time, nodes) });
    }

    [Test]
    public async Task GoMoveTime_IgnoresMoveOverhead()
    {
        var searched = await RunGo(WhiteToMove, "go movetime 250 wtime 1500", 1000);

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, new TimeBudget.Fixed(TimeSpan.FromMilliseconds(250)), null) });
    }

    [Test]
    public async Task Go_AppliesDefaultMoveOverhead()
    {
        var searched = await RunGo(WhiteToMove, "go wtime 8000 movestogo 4", moveOverheadMilliseconds: null);

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, TimeBudget.Clock.Allocate(8_000, 0, 4, 10), null) });
    }

    [Test]
    public async Task GoClock_WithMultipleThreadsOnOnlyMove_StopsHelpersCleanlyAfterDepthOne()
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse(OnlyMove));
        engine.SetThreadCount(4);
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        var completedDepths = new List<int>();
        var searchCompleted = new TaskCompletionSource<SearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new SearchSession(output, engine, (limits, reporting, cancellationToken, _) =>
        {
            var searched = engine.FindBestMove(limits, reporting with
            {
                OnReport = report =>
                {
                    if (report is SearchReport.DepthCompleted completed)
                    {
                        completedDepths.Add(completed.Result.Depth);
                    }

                    reporting.OnReport(report);
                },
            }, cancellationToken);
            searchCompleted.SetResult(searched);
            return searched;
        });

        SearchResult result;
        TimeSpan elapsed;
        var start = Stopwatch.GetTimestamp();
        try
        {
            await GoCommand.HandleAsync(engine, session, output, Options(engine), "go wtime 600000 btime 600000".Split(' '));
            result = await searchCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            elapsed = Stopwatch.GetElapsedTime(start);
        }
        finally
        {
            await session.StopAsync();
        }

        Span<Move> legalMoves = stackalloc Move[Move.MaxLegalMoves];
        var legalMoveCount = engine.WriteLegalMoves(legalMoves);
        var onlyLegalMove = legalMoves[0].ToString();
        var lines = transcript.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var followUp = engine.FindBestMove(new SearchLimits(Depth: 2));

        await Assert.That(elapsed).IsLessThan(TimeSpan.FromSeconds(5));
        await Assert.That(completedDepths).IsEquivalentTo(new[] { 1 });
        await Assert.That(result.Depth).IsEqualTo(1);
        await Assert.That(result.BestMove?.ToString()).IsEqualTo("h8h7");
        await Assert.That(legalMoveCount).IsEqualTo(1);
        await Assert.That(onlyLegalMove).IsEqualTo("h8h7");
        await Assert.That(engine.WhiteToMove).IsFalse();
        await Assert.That(lines[^1]).IsEqualTo("bestmove h8h7");
        await Assert.That(lines[..^1].All(line => line.StartsWith("info depth 1 ", StringComparison.Ordinal))).IsTrue();
        await Assert.That(lines.Length).IsEqualTo(3);
        await Assert.That(followUp.Depth).IsEqualTo(2);
        await Assert.That(followUp.BestMove?.ToString()).IsEqualTo("h8h7");
    }

    [Test]
    [Arguments("go")]
    [Arguments("go infinite")]
    [Arguments("go depth abc")]
    [Arguments("go infinite nodes 400")]
    [Arguments("go nodes 400 infinite")]
    [Arguments("go infinite mate 1")]
    public async Task GoParse_SearchWaitsForStop(string command)
    {
        var request = (GoRequest.Search)Parse(command);

        await Assert.That(request.Delivery).IsEqualTo(BestMoveDelivery.OnStop);
    }

    [Test]
    [Arguments("go nodes 400")]
    [Arguments("go depth 5")]
    [Arguments("go mate 1")]
    [Arguments("go mate 1 movetime 200")]
    [Arguments("go movetime 250")]
    [Arguments("go wtime 3000000000 btime 3000000000")]
    [Arguments("go wtime 0 btime 60000")]
    public async Task GoParse_SearchDeliversBestMoveOnCompletion(string command)
    {
        var request = (GoRequest.Search)Parse(command);

        await Assert.That(request.Delivery).IsEqualTo(BestMoveDelivery.OnCompletion);
    }

    [Test]
    [Arguments("go mate 3", 3)]
    [Arguments("go mate 0", 1)]
    [Arguments("go mate -2", 1)]
    [Arguments("go mate x", null)]
    [Arguments("go infinite mate 2", null)]
    public async Task GoParse_ParsesMateLimit(string command, int? mate)
    {
        var request = (GoRequest.Search)Parse(command);

        await Assert.That(request.Limits.Mate).IsEqualTo(mate);
    }

    [Test]
    public async Task GoParse_PonderWithoutLimits_WaitsForStopAfterPonderHit()
    {
        var request = Parse("go ponder");
        GoRequest expected = new GoRequest.Ponder(new GoRequest.Search(new SearchLimits(), BestMoveDelivery.OnStop));

        await Assert.That(request).IsEqualTo(expected);
    }

    [Test]
    public async Task GoParse_PonderWithClock_DeliversBestMoveOnCompletionAfterPonderHit()
    {
        var request = Parse("go wtime 60000 btime 60000 ponder");
        var limits = new SearchLimits(Time: TimeBudget.Clock.Allocate(60_000, 0, null, 0));
        GoRequest expected = new GoRequest.Ponder(new GoRequest.Search(limits, BestMoveDelivery.OnCompletion));

        await Assert.That(request).IsEqualTo(expected);
    }

    [Test]
    [Arguments("go perft 3", 3)]
    [Arguments("go perft -2", 0)]
    public async Task GoParse_PerftUsesNonNegativeDepth(string command, int depth)
    {
        var request = Parse(command);

        await Assert.That(request).IsEqualTo(new GoRequest.Perft(depth));
    }

    [Test]
    [Arguments("go depth 4 searchmoves h2h3", "h2h3", 4, false)]
    [Arguments("go searchmoves h2h3 a2a3 depth 4", "h2h3 a2a3", 4, false)]
    [Arguments("go searchmoves e2e5 garbage h2h3 wtime 1000", "h2h3", null, true)]
    [Arguments("go searchmoves H2H3 INFINITE", "h2h3", null, false)]
    public async Task GoParse_SearchMovesKeepsOnlyLegalMoves(string command, string expectedMoves, int? depth, bool hasTime)
    {
        var request = (GoRequest.Search)Parse(command);

        await Assert.That(request.Limits.SearchMoves).IsEquivalentTo(GeneratedMoves(new VeloceEngine(), expectedMoves));
        await Assert.That(request.Limits.Depth).IsEqualTo(depth);
        await Assert.That(request.Limits.Time is not null).IsEqualTo(hasTime);
        await Assert.That(request.NoLegalSearchMoves).IsFalse();
    }

    [Test]
    public async Task GoParse_SpecialSearchMovesEqualGeneratedMoves()
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse("r3k3/1P6/8/3pP3/8/8/8/R3K2R w KQ d6 0 1"));

        var request = (GoRequest.Search)GoCommand.Parse("go searchmoves e5d6 E1G1 e1c1 b7a8Q b7b8n".Split(' '), engine, Options(engine));

        await Assert.That(request.Limits.SearchMoves).IsEquivalentTo(GeneratedMoves(engine, "e5d6 e1g1 e1c1 b7a8q b7b8n"));
    }

    [Test]
    [Arguments("go depth 4 searchmoves e2e5", true)]
    [Arguments("go depth 4 searchmoves", false)]
    [Arguments("go depth 4 searchmoves MATE h2h3", false)]
    public async Task GoParse_SearchMovesWithoutLegalMatchesLeavesSearchUnrestricted(string command, bool noLegalSearchMoves)
    {
        var request = (GoRequest.Search)Parse(command);

        await Assert.That(request.Limits.SearchMoves).IsNull();
        await Assert.That(request.NoLegalSearchMoves).IsEqualTo(noLegalSearchMoves);
    }

    [Test]
    public async Task Go_WithPonderOptionEnabled_AllocatesPonderTimeBudget()
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse(WhiteToMove));
        var options = Options(engine, moveOverheadMilliseconds: 0);
        options.Set("Ponder", "true");
        var request = GoCommand.Parse("go wtime 60000 btime 60000".Split(' '), engine, options);

        await Assert.That(request).IsEqualTo(new GoRequest.Search(
            new SearchLimits(Time: TimeBudget.Clock.Allocate(60_000, 0, null, 0, ponder: true)),
            BestMoveDelivery.OnCompletion));
    }

    [Test]
    public async Task GoPonder_SearchesOnceWithTheClockLimits()
    {
        var searched = await RunGo(WhiteToMove, "go ponder wtime 60000 btime 60000 nodes 700");

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, TimeBudget.Clock.Allocate(60_000, 0, null, 0), 700) });
    }

    [Test]
    public async Task GoPonder_SearchesWithTheMoveOverheadAdjustedClock()
    {
        var searched = await RunGo(WhiteToMove, "go ponder wtime 60000 btime 60000 nodes 700", 1000);

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, TimeBudget.Clock.Allocate(60_000, 0, null, 1_000), 700) });
    }

    [Test]
    public async Task GoPonder_KeepsSearchMoves()
    {
        var engine = new VeloceEngine();
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        var searched = new List<SearchLimits>();
        var session = new SearchSession(output, engine, (limits, _, _, _) =>
        {
            lock (searched)
            {
                searched.Add(limits);
            }

            return new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);
        });

        await GoCommand.HandleAsync(engine, session, output, Options(engine), "go ponder wtime 60000 btime 60000 searchmoves h2h3".Split(' '));
        session.PonderHit();
        await session.StopAsync();

        await Assert.That(searched.Count).IsEqualTo(1);
        await Assert.That(searched[0].SearchMoves?.Select(move => UciFormatting.FormatMove(move, chess960: false))).IsEquivalentTo(new[] { "h2h3" });
    }

    [Test]
    [Arguments("go depth 4")]
    [Arguments("go wtime 60000 btime 60000")]
    [Arguments("go infinite")]
    public async Task GoParse_CarriesMultiPvIntoSearchLimits(string command)
    {
        var request = (GoRequest.Search)Parse(command, multiPv: 3);

        await Assert.That(request.Limits.MultiPv).IsEqualTo(3);
    }

    [Test]
    public async Task GoPonder_KeepsMultiPv()
    {
        var engine = new VeloceEngine();
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        var searched = new List<SearchLimits>();
        var session = new SearchSession(output, engine, (limits, _, _, _) =>
        {
            lock (searched)
            {
                searched.Add(limits);
            }

            return new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);
        });

        await GoCommand.HandleAsync(engine, session, output, Options(engine, multiPv: 3), "go ponder wtime 60000 btime 60000".Split(' '));
        session.PonderHit();
        await session.StopAsync();

        await Assert.That(searched.Select(limits => limits.MultiPv)).IsEquivalentTo(new[] { 3 });
    }

    [Test]
    public async Task GoPerft_StopsPonderSearchBeforeWritingCounts()
    {
        var engine = new VeloceEngine();
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        var searches = 0;
        var session = new SearchSession(output, engine, (_, _, _, _) =>
        {
            Interlocked.Increment(ref searches);
            return new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);
        });

        await GoCommand.HandleAsync(engine, session, output, Options(engine), ["go", "ponder"]);
        await GoCommand.HandleAsync(engine, session, output, Options(engine), ["go", "perft", "1"]);
        session.PonderHit();
        await session.StopAsync();

        var lines = transcript.ToString().Split(Environment.NewLine);
        var bestMoveIndex = Array.IndexOf(lines, "bestmove 0000");
        var firstRootCountIndex = Array.FindIndex(lines, line => line.EndsWith(": 1", StringComparison.Ordinal));
        await Assert.That(searches).IsEqualTo(1);
        await Assert.That(lines.Count(line => line.StartsWith("bestmove ", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(bestMoveIndex).IsGreaterThanOrEqualTo(0);
        await Assert.That(bestMoveIndex).IsLessThan(firstRootCountIndex);
        await Assert.That(lines).Contains("Nodes searched: 20");
    }

    [Test]
    [Arguments("bbqnnrkr/pppppppp/8/8/8/8/PPPPPPPP/BBQNNRKR w HFhf - 0 1", 9006)]
    [Arguments("nrnkrqbb/pppppppp/8/8/8/8/PPPPPPPP/NRNKRQBB w KQkq - 0 1", 7782)]
    [Arguments("rk5r/pppppppp/8/8/8/8/PPPPPPPP/RK5R w KQkq - 0 1", 13518)]
    [Arguments("1r4kr/pppppppp/8/8/8/8/PPPPPPPP/1R4KR w HBhb - 0 1", 13518)]
    public async Task GoPerft_Chess960Position_MatchesTheChessLitePerftSuiteAtDepthThree(string fen, long nodes)
    {
        var lines = await Transcript(new VeloceEngine(), "true", $"position fen {fen}", "go perft 3");

        await Assert.That(lines).Contains($"Nodes searched: {nodes}");
    }

    [Test]
    [Arguments("false", "r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1", "e1g1 e1c1")]
    [Arguments("true", "r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1", "e1h1 e1a1")]
    [Arguments("true", "rk5r/pppppppp/8/8/8/8/PPPPPPPP/RK5R w HAha - 0 1", "b1h1 b1a1 b1c1")]
    public async Task GoPerft_RootCastles_UseTheNotationUciChess960Selects(string chess960, string fen, string expectedMoves)
    {
        var lines = await Transcript(new VeloceEngine(), chess960, $"position fen {fen}", "go perft 1");

        foreach (var move in expectedMoves.Split(' '))
        {
            await Assert.That(lines).Contains($"{move}: 1");
        }
    }

    [Test]
    public async Task Go_Chess960SearchMovesCastle_ReportsTheCastleInKingToRookNotation()
    {
        var lines = await Transcript(new VeloceEngine(), "true", "position fen rk5r/pppppppp/8/8/8/8/PPPPPPPP/RK5R w HAha - 0 1", "go depth 3 searchmoves b1a1");

        await Assert.That(lines.Any(line => line.Contains(" currmove b1a1 ", StringComparison.Ordinal))).IsTrue();
        await Assert.That(lines.Any(line => line.Contains(" pv b1a1", StringComparison.Ordinal))).IsTrue();
        await Assert.That(lines[^1]).StartsWith("bestmove b1a1");
    }

    [Test]
    public async Task Go_AfterAChess960Castle_ReturnsALegalBestMove()
    {
        var engine = new VeloceEngine();

        var lines = await Transcript(engine, "true", "position fen rk5r/pppppppp/8/8/8/8/PPPPPPPP/RK5R w HAha - 0 1 moves b1a1", "go depth 6");

        await Assert.That(lines.Where(line => line.StartsWith("info string ", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(engine.WhiteToMove).IsFalse();
        await Assert.That(engine.TryParseUciMove(lines[^1].Split(' ')[1], out _)).IsTrue();
    }

    private static async Task<string[]> Transcript(VeloceEngine engine, string chess960, string position, string go)
    {
        var options = new UciOptions(engine);
        options.Set("UCI_Chess960", chess960);
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        var session = new SearchSession(output, engine, (limits, reporting, token, _) =>
            engine.FindBestMove(limits, reporting with { ProgressDelay = TimeSpan.Zero }, token));

        PositionCommand.Handle(engine, output, position.Split(' '));
        await GoCommand.HandleAsync(engine, session, output, options, go.Split(' '));
        await session.WaitForSearchAsync();

        return transcript.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    private static GoRequest Parse(string command, int multiPv = 1)
    {
        var engine = new VeloceEngine();
        return GoCommand.Parse(command.Split(' '), engine, Options(engine, multiPv: multiPv));
    }

    private static UciOptions Options(VeloceEngine engine, int moveOverheadMilliseconds = 0, int multiPv = 1)
    {
        var options = new UciOptions(engine);
        options.Set("Move Overhead", moveOverheadMilliseconds.ToString(CultureInfo.InvariantCulture));
        options.Set("MultiPV", multiPv.ToString(CultureInfo.InvariantCulture));
        return options;
    }

    private static Move[] GeneratedMoves(VeloceEngine engine, string uciMoves)
    {
        Span<Move> legalMoves = stackalloc Move[Move.MaxLegalMoves];
        var legalMoveCount = engine.WriteLegalMoves(legalMoves);
        var moves = uciMoves.Split(' ');
        var generated = new Move[moves.Length];
        for (var i = 0; i < moves.Length; i++)
        {
            generated[i] = TestMoves.Find(legalMoves, legalMoveCount, moves[i]);
        }

        return generated;
    }

    private static (int? Depth, TimeBudget? Time, long? Nodes) Limits(int? depth, TimeBudget? time, long? nodes)
    {
        return (depth, time, nodes);
    }

    private static async Task<List<(int? Depth, TimeBudget? Time, long? Nodes)>> RunGo(string fen, string command, int? moveOverheadMilliseconds = 0)
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse(fen));
        var options = moveOverheadMilliseconds is { } overhead ? Options(engine, overhead) : new UciOptions(engine);
        var output = new UciWriter(new StringWriter());
        var searched = new List<(int? Depth, TimeBudget? Time, long? Nodes)>();
        var session = new SearchSession(output, engine, (limits, _, _, _) =>
        {
            lock (searched)
            {
                searched.Add((limits.Depth, limits.Time, limits.Nodes));
            }

            return new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);
        });

        await GoCommand.HandleAsync(engine, session, output, options, command.Split(' '));
        session.PonderHit();
        await session.StopAsync();

        return searched;
    }
}
