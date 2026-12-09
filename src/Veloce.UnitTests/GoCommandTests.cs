using System.Diagnostics;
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
    [Arguments(WhiteToMove, "go", null, null, null, null)]
    [Arguments(WhiteToMove, "go depth 5 nodes 300", 5, null, null, 300L)]
    [Arguments(WhiteToMove, "go depth 0", 1, null, null, null)]
    [Arguments(WhiteToMove, "go movetime 250", null, null, 250L, null)]
    [Arguments(WhiteToMove, "go movetime 250 depth 4 nodes 900", 4, null, 250L, 900L)]
    [Arguments(WhiteToMove, "go wtime 8000 movestogo 4", null, 950_000L, 1900L, null)]
    [Arguments(WhiteToMove, "go wtime 8000 movestogo 4 movetime 1900", null, null, 1900L, null)]
    [Arguments(WhiteToMove, "go wtime 60000 btime 30000 winc 1000 binc 500", null, 1_850_000L, 3700L, null)]
    [Arguments(BlackToMove, "go wtime 60000 btime 30000 winc 1000 binc 500", null, 912_500L, 1825L, null)]
    [Arguments(WhiteToMove, "go wtime 10000 btime 10000 movestogo 5 depth 6", 6, 950_000L, 1900L, null)]
    [Arguments(WhiteToMove, "go wtime 3000000000 btime 3000000000", null, 74_999_975_000L, 149_999_950L, null)]
    [Arguments(WhiteToMove, "go wtime 30000000000 btime 30000000000", null, 749_999_975_000L, 1_499_999_950L, null)]
    [Arguments(WhiteToMove, "go wtime 3000000000 btime 3000000000 movestogo 1", null, 1_499_999_500_000L, 2_999_999_000L, null)]
    [Arguments(WhiteToMove, "go movetime 3000000000", null, null, 3_000_000_000L, null)]
    [Arguments(WhiteToMove, "go movetime 9223372036854775807", null, null, 922_337_203_685_477L, null)]
    [Arguments(WhiteToMove, "go wtime 9223372036854775807 winc 9223372036854775807 movestogo 1", null, 461_168_601_842_738_500L, 922_337_203_685_477L, null)]
    [Arguments(WhiteToMove, "go wtime 1000 btime 1000 winc 9223372036854775807", null, 475_000L, 950L, null)]
    [Arguments(BlackToMove, "go btime 60000 binc 9223372036854775807", null, 29_500_000L, 59_000L, null)]
    [Arguments(WhiteToMove, "go wtime 0 btime 60000", null, 500L, 1L, null)]
    [Arguments(WhiteToMove, "go btime 60000", null, null, null, null)]
    [Arguments(WhiteToMove, "go nodes 300", null, null, null, 300L)]
    [Arguments(WhiteToMove, "go perft invalid depth 2", 2, null, null, null)]
    [Arguments(WhiteToMove, "go infinite nodes 400", null, null, null, 400L)]
    [Arguments(OnlyMove, "go wtime 60000 btime 60000", 1, 1_475_000L, 2950L, null)]
    [Arguments(OnlyMove, "go wtime 60000 btime 60000 depth 10", 1, 1_475_000L, 2950L, null)]
    [Arguments(OnlyMove, "go wtime 60000 btime 60000 nodes 5000", 1, 1_475_000L, 2950L, 5000L)]
    [Arguments(OnlyMove, "go movetime 250", null, null, 250L, null)]
    [Arguments(OnlyMove, "go wtime 60000 btime 60000 movetime 250", null, null, 250L, null)]
    [Arguments(OnlyMove, "go wtime 60000", null, null, null, null)]
    [Arguments(OnlyMove, "go infinite", null, null, null, null)]
    [Arguments(OnlyMove, "go depth 200", 200, null, null, null)]
    public async Task Go_PassesLimitsToSearch(string fen, string command, int? depth, long? softMicroseconds, long? hardMilliseconds, long? nodes)
    {
        var (searched, _) = await RunGo(fen, command);

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(depth, softMicroseconds, hardMilliseconds, nodes) });
    }

    [Test]
    [Arguments(WhiteToMove, "go wtime 1500 btime 1500", 1000, 11_500L, 23L)]
    [Arguments(WhiteToMove, "go wtime 2000 winc 100000", 1000, 475_000L, 950L)]
    [Arguments(WhiteToMove, "go wtime 800 btime 800", 1000, 500L, 1L)]
    [Arguments(BlackToMove, "go wtime 60000 btime 3000", 5000, 500L, 1L)]
    [Arguments(WhiteToMove, "go movetime 250 wtime 1500", 1000, null, 250L)]
    public async Task Go_SubtractsMoveOverheadFromClock(string fen, string command, int moveOverhead, long? softMicroseconds, long hardMilliseconds)
    {
        var (searched, _) = await RunGo(fen, command, moveOverhead);

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, softMicroseconds, hardMilliseconds, null) });
    }

    [Test]
    public async Task Go_AppliesDefaultMoveOverhead()
    {
        var (searched, _) = await RunGo(WhiteToMove, "go wtime 8000 movestogo 4", new UciOptions(new VeloceEngine()).MoveOverheadMilliseconds);

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, 948_500, 1897, null) });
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
        var session = new SearchSession(output, engine, (limits, reporting, cancellationToken) =>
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
            await GoCommand.HandleAsync(engine, session, output, 0, multiPv: 1, "go wtime 600000 btime 600000".Split(' '));
            result = await searchCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            elapsed = Stopwatch.GetElapsedTime(start);
        }
        finally
        {
            await session.StopAsync();
        }

        Span<Move> legalMoves = stackalloc Move[218];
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
        var request = (GoRequest.Search)GoCommand.Parse(command.Split(' '), new VeloceEngine(), moveOverheadMilliseconds: 0, multiPv: 1);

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
        var request = (GoRequest.Search)GoCommand.Parse(command.Split(' '), new VeloceEngine(), moveOverheadMilliseconds: 0, multiPv: 1);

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
        var request = (GoRequest.Search)GoCommand.Parse(command.Split(' '), new VeloceEngine(), moveOverheadMilliseconds: 0, multiPv: 1);

        await Assert.That(request.Limits.Mate).IsEqualTo(mate);
    }

    [Test]
    public async Task GoParse_PonderWithoutLimits_WaitsForStopAfterPonderHit()
    {
        var request = GoCommand.Parse(["go", "ponder"], new VeloceEngine(), moveOverheadMilliseconds: 0, multiPv: 1);
        GoRequest expected = new GoRequest.Ponder(new GoRequest.Search(new SearchLimits(), BestMoveDelivery.OnStop));

        await Assert.That(request).IsEqualTo(expected);
    }

    [Test]
    public async Task GoParse_PonderWithClock_DeliversBestMoveOnCompletionAfterPonderHit()
    {
        var request = GoCommand.Parse("go wtime 60000 btime 60000 ponder".Split(' '), new VeloceEngine(), moveOverheadMilliseconds: 0, multiPv: 1);
        var limits = new SearchLimits(Time: new TimeBudget.Clock(TimeSpan.FromMilliseconds(1475), TimeSpan.FromMilliseconds(2950)));
        GoRequest expected = new GoRequest.Ponder(new GoRequest.Search(limits, BestMoveDelivery.OnCompletion));

        await Assert.That(request).IsEqualTo(expected);
    }

    [Test]
    [Arguments("go perft 3", 3)]
    [Arguments("go perft -2", 0)]
    public async Task GoParse_PerftUsesNonNegativeDepth(string command, int depth)
    {
        var request = GoCommand.Parse(command.Split(' '), new VeloceEngine(), moveOverheadMilliseconds: 0, multiPv: 1);

        await Assert.That(request).IsEqualTo(new GoRequest.Perft(depth));
    }

    [Test]
    [Arguments("go depth 4 searchmoves h2h3", "h2h3", 4, false)]
    [Arguments("go searchmoves h2h3 a2a3 depth 4", "h2h3 a2a3", 4, false)]
    [Arguments("go searchmoves e2e5 garbage h2h3 wtime 1000", "h2h3", null, true)]
    [Arguments("go searchmoves H2H3 INFINITE", "h2h3", null, false)]
    public async Task GoParse_SearchMovesKeepsOnlyLegalMoves(string command, string expectedMoves, int? depth, bool hasTime)
    {
        var request = ParseFromStartPosition(command);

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

        var request = (GoRequest.Search)GoCommand.Parse("go searchmoves e5d6 E1G1 e1c1 b7a8Q b7b8n".Split(' '), engine, 0, multiPv: 1);

        await Assert.That(request.Limits.SearchMoves).IsEquivalentTo(GeneratedMoves(engine, "e5d6 e1g1 e1c1 b7a8q b7b8n"));
    }

    [Test]
    public async Task GoParse_ClockSearchWithSingleSearchMoveOnMultiMoveRoot_KeepsDepthUnlimited()
    {
        var request = ParseFromStartPosition("go wtime 60000 btime 60000 searchmoves e2e4");

        await Assert.That(request.Limits.Depth).IsNull();
    }

    [Test]
    [Arguments("go depth 4 searchmoves e2e5", true)]
    [Arguments("go depth 4 searchmoves", false)]
    [Arguments("go depth 4 searchmoves MATE h2h3", false)]
    public async Task GoParse_SearchMovesWithoutLegalMatchesLeavesSearchUnrestricted(string command, bool noLegalSearchMoves)
    {
        var request = ParseFromStartPosition(command);

        await Assert.That(request.Limits.SearchMoves).IsNull();
        await Assert.That(request.NoLegalSearchMoves).IsEqualTo(noLegalSearchMoves);
    }

    [Test]
    public async Task GoPonder_SearchesWithoutTimeAndKeepsClockLimitsForPonderHit()
    {
        var (searched, pending) = await RunGo(WhiteToMove, "go ponder wtime 60000 btime 60000 nodes 700");

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, null, null, 700) });
        await Assert.That(pending).IsEqualTo(Limits(null, 1_475_000, 2950, 700));
    }

    [Test]
    public async Task GoPonder_OnOnlyMove_PondersWithoutDepthAndLimitsPonderHitToDepthOne()
    {
        var (searched, pending) = await RunGo(OnlyMove, "go ponder wtime 60000 btime 60000");

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, null, null, null) });
        await Assert.That(pending).IsEqualTo(Limits(1, 1_475_000, 2950, null));
    }

    [Test]
    public async Task GoPonder_KeepsMoveOverheadAdjustedBudgetForPonderHit()
    {
        var (searched, pending) = await RunGo(WhiteToMove, "go ponder wtime 60000 btime 60000 nodes 700", 1000);

        await Assert.That(searched).IsEquivalentTo(new[] { Limits(null, null, null, 700) });
        await Assert.That(pending).IsEqualTo(Limits(null, 1_450_000, 2900, 700));
    }

    [Test]
    public async Task GoPonder_KeepsSearchMovesBeforeAndAfterPonderHit()
    {
        var engine = new VeloceEngine();
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        SearchLimits? searched = null;
        var session = new SearchSession(output, engine, (limits, _, _) =>
        {
            searched = limits;
            return new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);
        });

        await GoCommand.HandleAsync(engine, session, output, 0, multiPv: 1, "go ponder wtime 60000 btime 60000 searchmoves h2h3".Split(' '));
        var pending = session.PendingPonderHit?.Limits;
        await session.StopAsync();

        await Assert.That(searched?.SearchMoves?.Select(UciFormatting.FormatMove)).IsEquivalentTo(new[] { "h2h3" });
        await Assert.That(pending?.SearchMoves?.Select(UciFormatting.FormatMove)).IsEquivalentTo(new[] { "h2h3" });
    }

    [Test]
    [Arguments("go depth 4")]
    [Arguments("go wtime 60000 btime 60000")]
    [Arguments("go infinite")]
    public async Task GoParse_CarriesMultiPvIntoSearchLimits(string command)
    {
        var request = (GoRequest.Search)GoCommand.Parse(command.Split(' '), new VeloceEngine(), moveOverheadMilliseconds: 0, multiPv: 3);

        await Assert.That(request.Limits.MultiPv).IsEqualTo(3);
    }

    [Test]
    public async Task GoPonder_KeepsMultiPvBeforeAndAfterPonderHit()
    {
        var engine = new VeloceEngine();
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        SearchLimits? searched = null;
        var session = new SearchSession(output, engine, (limits, _, _) =>
        {
            searched = limits;
            return new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);
        });

        await GoCommand.HandleAsync(engine, session, output, 0, multiPv: 3, "go ponder wtime 60000 btime 60000".Split(' '));
        var pending = session.PendingPonderHit?.Limits;
        await session.StopAsync();

        await Assert.That(searched?.MultiPv).IsEqualTo(3);
        await Assert.That(pending?.MultiPv).IsEqualTo(3);
    }

    [Test]
    public async Task GoPerft_StopsPonderSearchBeforeWritingCounts()
    {
        var engine = new VeloceEngine();
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        var session = new SearchSession(output, engine, (_, _, _) => new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]));

        await GoCommand.HandleAsync(engine, session, output, 0, multiPv: 1, ["go", "ponder"]);
        var pendingBeforePerft = session.PendingPonderHit;
        await GoCommand.HandleAsync(engine, session, output, 0, multiPv: 1, ["go", "perft", "1"]);
        var pendingAfterPerft = session.PendingPonderHit;
        var lines = transcript.ToString().Split(Environment.NewLine);
        await session.StopAsync();

        var bestMoveIndex = Array.IndexOf(lines, "bestmove 0000");
        var firstRootCountIndex = Array.FindIndex(lines, line => line.EndsWith(": 1", StringComparison.Ordinal));
        await Assert.That(pendingBeforePerft.HasValue).IsTrue();
        await Assert.That(pendingAfterPerft.HasValue).IsFalse();
        await Assert.That(bestMoveIndex).IsGreaterThanOrEqualTo(0);
        await Assert.That(bestMoveIndex).IsLessThan(firstRootCountIndex);
        await Assert.That(lines).Contains("Nodes searched: 20");
    }

    private static GoRequest.Search ParseFromStartPosition(string command)
    {
        return (GoRequest.Search)GoCommand.Parse(command.Split(' '), new VeloceEngine(), 0, multiPv: 1);
    }

    private static Move[] GeneratedMoves(VeloceEngine engine, string uciMoves)
    {
        Span<Move> legalMoves = stackalloc Move[218];
        var legalMoveCount = engine.WriteLegalMoves(legalMoves);
        var moves = uciMoves.Split(' ');
        var generated = new Move[moves.Length];
        for (var i = 0; i < moves.Length; i++)
        {
            generated[i] = TestMoves.Find(legalMoves, legalMoveCount, moves[i]);
        }

        return generated;
    }

    private static (int? Depth, TimeBudget? Time, long? Nodes) Limits(int? depth, long? softMicroseconds, long? hardMilliseconds, long? nodes)
    {
        TimeBudget? time = (softMicroseconds, hardMilliseconds) switch
        {
            (null, { } hard) => new TimeBudget.Fixed(TimeSpan.FromMilliseconds(hard)),
            ({ } soft, { } hard) => new TimeBudget.Clock(TimeSpan.FromMicroseconds(soft), TimeSpan.FromMilliseconds(hard)),
            _ => null,
        };

        return (depth, time, nodes);
    }

    private static (int? Depth, TimeBudget? Time, long? Nodes)? Describe(SearchLimits? limits)
    {
        if (limits is null)
        {
            return null;
        }

        return (limits.Depth, limits.Time, limits.Nodes);
    }

    private static async Task<(List<(int? Depth, TimeBudget? Time, long? Nodes)> Searched, (int? Depth, TimeBudget? Time, long? Nodes)? Pending)> RunGo(string fen, string command, int moveOverheadMilliseconds = 0)
    {
        var engine = new VeloceEngine();
        engine.SetPosition(Fen.Parse(fen));
        var output = new UciWriter(new StringWriter());
        var searched = new List<(int? Depth, TimeBudget? Time, long? Nodes)>();
        var session = new SearchSession(output, engine, (limits, _, _) =>
        {
            lock (searched)
            {
                searched.Add(Describe(limits)!.Value);
            }

            return new SearchResult(0, 0, 0, TimeSpan.Zero, 0, [new SearchLine(new Score(0), [])]);
        });

        await GoCommand.HandleAsync(engine, session, output, moveOverheadMilliseconds, multiPv: 1, command.Split(' '));
        var pending = Describe(session.PendingPonderHit?.Limits);
        await session.StopAsync();

        return (searched, pending);
    }
}
