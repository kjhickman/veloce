using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using TUnit.Assertions.Enums;
using Veloce.Engine;
using Veloce.Evaluation.Nnue;
using Veloce.Search;
using Veloce.Uci;

namespace Veloce.UnitTests;

public class UciProcessTests
{
    private const string BestMovePattern = "^bestmove ([a-h][1-8][a-h][1-8][qrbn]?|0000)( ponder [a-h][1-8][a-h][1-8][qrbn]?)?$";
    private const string OnlyMove = "R6k/8/5K2/8/8/8/8/8 b - - 0 1";
    private const string OnlyMoveInstantDraw = "8/8/8/8/8/8/r1k5/K7 w - - 0 1";
    private const int PawnCentipawns = 100;

    private static readonly string ThreePieceTables = Path.Combine(AppContext.BaseDirectory, "TestData", "Syzygy");

    [Test]
    public async Task UciProcess_FirstSearch_MatchesFreshEngine()
    {
        using var process = StartUciProcess();

        await SendLine(process, "go depth 5");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var expected = new VeloceEngine().FindBestMove(new SearchLimits(Depth: 5));
        var nodes = Regex.Match(output[^2], @"\bnodes (\d+)\b").Groups[1].Value;
        await Assert.That(nodes).IsEqualTo(expected.Nodes.ToString(CultureInfo.InvariantCulture));
        await Assert.That(output[^1].Split(' ')[1]).IsEqualTo(UciFormatting.FormatMove(expected.PrincipalVariation[0], chess960: false));
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_FirstSearchOnOneProcessor_UsesAboutAsMuchCpuAsRepeatSearch()
    {
        using var process = StartUciProcess(singleProcessor: true);

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "isready");
        await ReadUntil(process, line => line == "readyok");

        var firstSearchCpu = await MeasureSearchCpu(process);
        await SendLine(process, "ucinewgame");
        await SendLine(process, "isready");
        await ReadUntil(process, line => line == "readyok");
        var repeatSearchCpu = await MeasureSearchCpu(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(firstSearchCpu - repeatSearchCpu).IsLessThan(TimeSpan.FromMilliseconds(25));
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    [NotInParallel]
    public async Task UciProcess_GoMoveTimeWithMoreThreadsThanProcessors_StopsAtHardLimit()
    {
        using var process = StartUciProcess(singleProcessor: true);

        await SendLine(process, "setoption name Threads value 2");
        await SendLine(process, "isready");
        await ReadUntil(process, line => line == "readyok");

        var start = Stopwatch.GetTimestamp();
        await SendLine(process, "go movetime 200");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));
        var elapsed = Stopwatch.GetElapsedTime(start);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(elapsed).IsLessThan(TimeSpan.FromMilliseconds(500));
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_RespondsToBasicTranscript()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "isready");
        await ReadUntil(process, line => line == "readyok");

        await SendLine(process, "ucinewgame");
        await SendLine(process, "position startpos moves e2e4 e7e5");
        await SendLine(process, "go depth 1");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_Uci_AdvertisesVersionAndOptions()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        var output = await ReadUntilOutput(process, line => line == "uciok");

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        string[] expectedOptions =
        [
            $"option name Threads type spin default 1 min 1 max {VeloceEngine.MaximumThreadCount}",
            "option name Hash type spin default 16 min 1 max 16384",
            "option name Clear Hash type button",
            "option name Ponder type check default false",
            "option name UCI_Chess960 type check default false",
            "option name MultiPV type spin default 1 min 1 max 256",
            "option name Move Overhead type spin default 10 min 0 max 5000",
            "option name EvalFile type string default <empty>",
            "option name SyzygyPath type string default <empty>",
            "option name SyzygyProbeDepth type spin default 1 min 1 max 100",
            "option name Syzygy50MoveRule type check default true",
            "option name SyzygyProbeLimit type spin default 7 min 0 max 7",
        ];
        await Assert.That(Regex.IsMatch(output[0], "^id name Veloce \\d+\\.\\d+\\.\\d+(-[0-9A-Za-z.]+)?$")).IsTrue();
        await Assert.That(output.Where(line => line.StartsWith("option ", StringComparison.Ordinal))).IsEquivalentTo(expectedOptions);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoMoveTime_ReturnsBestMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos");
        await SendLine(process, "go movetime 50");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoMoveTime200_PrintsOnlyCompletedDepthsBeforeBestMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, "position startpos");
        await SendLine(process, "go movetime 200");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(output.Count(line => Regex.IsMatch(line, "^info depth \\d+ seldepth "))).IsGreaterThan(1);
        await Assert.That(output.Any(line => line.Contains(" currmove ", StringComparison.Ordinal) || line.StartsWith("info nodes ", StringComparison.Ordinal))).IsFalse();
        await Assert.That(output[..^2].Any(line => line.Contains("bound", StringComparison.Ordinal))).IsFalse();
        await AssertBestMoveLine(output[^1]);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoMoveTimeAboveTimerMax_SearchesWithoutError()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos");
        await SendLine(process, "go movetime 5000000000 depth 1");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(output.Any(line => line.StartsWith("info string ", StringComparison.Ordinal))).IsFalse();
        await AssertBestMoveLine(output[^1]);
        await Assert.That(new VeloceEngine().Game.Position.TryParseUciMove(output[^1].Split(' ')[1], out _)).IsTrue();
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments(1)]
    [Arguments(4)]
    public async Task UciProcess_GoClockOnOnlyMove_ReturnsAfterFirstDepth(int threads)
    {
        using var process = StartUciProcess();

        await SendLine(process, $"setoption name Threads value {threads}");
        await SendLine(process, $"position fen {OnlyMove}");
        await SendLine(process, "go wtime 60000 btime 60000");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertOnlyFirstDepth(output);
        await Assert.That(output[^1]).IsEqualTo("bestmove h8h7");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments("go movetime 5000", 2, Negamax.MaxSearchPly)]
    [Arguments("go wtime 60000 btime 60000 movetime 5000 depth 3", 3, 3)]
    public async Task UciProcess_GoMoveTimeOnOnlyMove_DoesNotStopAtFirstDepth(string command, int minimumDepth, int maximumDepth)
    {
        using var process = StartUciProcess();

        await SendLine(process, $"position fen {OnlyMoveInstantDraw}");
        await SendLine(process, command);
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(SearchDepths(output).Max()).IsGreaterThanOrEqualTo(minimumDepth).And.IsLessThanOrEqualTo(maximumDepth);
        await Assert.That(output[^1]).IsEqualTo("bestmove a1a2");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoDepth_EmitsSearchInfoBeforeBestMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos");
        await SendLine(process, "go depth 2");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var bestMoveIndex = output.FindIndex(line => line.StartsWith("bestmove ", StringComparison.Ordinal));
        var infoIndex = output.FindIndex(line => Regex.IsMatch(
            line,
            "^info depth 1 seldepth \\d+ multipv 1 score (cp -?\\d+|mate -?\\d+) nodes \\d+ nps \\d+ time \\d+ hashfull \\d+ tbhits 0 pv [a-h][1-8][a-h][1-8][qrbn]?( [a-h][1-8][a-h][1-8][qrbn]?)*$"));

        await Assert.That(infoIndex).IsGreaterThanOrEqualTo(0);
        await Assert.That(infoIndex).IsLessThan(bestMoveIndex);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_MultiPv_ReportsDistinctLinesBestFirstAtEachDepth()
    {
        using var process = StartUciProcess();

        await SendLine(process, "setoption name MultiPV value 3");
        await SendLine(process, "position startpos");
        await SendLine(process, "go depth 5");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var blocks = InfoBlocks(output, 3);
        await Assert.That(blocks.Select(block => block[0].Depth)).IsEquivalentTo(new[] { 1, 2, 3, 4, 5, 5 }, CollectionOrdering.Matching);
        foreach (var block in blocks)
        {
            await Assert.That(block.Select(info => info.MultiPv)).IsEquivalentTo(new[] { 1, 2, 3 }, CollectionOrdering.Matching);
            await Assert.That(block.Select(info => info.Depth).Distinct().Count()).IsEqualTo(1);
            await Assert.That(block.Select(info => info.BestMove).Distinct().Count()).IsEqualTo(3);
            foreach (var (better, worse) in block.Zip(block.Skip(1)))
            {
                await Assert.That(better.Centipawns).IsGreaterThanOrEqualTo(worse.Centipawns);
            }
        }

        await AssertBestMoveLine(output[^1]);
        await Assert.That(output[^1].Split(' ')[1]).IsEqualTo(blocks[^1][0].BestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_MultiPvAboveLegalMoveCount_ReportsEachLegalMoveOncePerDepth()
    {
        string[] legalMoves = ["a1b1", "a1b2", "a2a3", "a2a4"];
        using var process = StartUciProcess();

        await SendLine(process, "setoption name MultiPV value 256");
        await SendLine(process, "position fen 7k/8/8/8/8/8/P7/K7 w - - 0 1");
        await SendLine(process, "go depth 3");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var blocks = InfoBlocks(output, legalMoves.Length);
        await Assert.That(blocks.Select(block => block[0].Depth)).IsEquivalentTo(new[] { 1, 2, 3, 3 }, CollectionOrdering.Matching);
        foreach (var block in blocks)
        {
            await Assert.That(block.Select(info => info.MultiPv)).IsEquivalentTo(new[] { 1, 2, 3, 4 }, CollectionOrdering.Matching);
            await Assert.That(block.Select(info => info.BestMove)).IsEquivalentTo(legalMoves);
        }

        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoNodesInterruptsAspirationFailHigh_ReportsLowerBound()
    {
        const string position = "position fen 7k/3r1r2/8/8/4N3/8/8/R3R2K w - - 0 1";
        using var network = new TempFile(TestNetworks.MaterialFile());
        using var process = StartUciProcess();

        await SendLine(process, $"setoption name EvalFile value {network.Path}");
        await SendLine(process, position);
        await SendLine(process, "go infinite");
        SearchInfo? lastCompleted = null;
        SearchInfo? failHigh = null;
        await ReadUntil(process, line =>
        {
            if (ParseSearchInfo(line) is not { } info) return false;
            if (lastCompleted is { } previous && info.Centipawns - previous.Centipawns >= PawnCentipawns)
            {
                failHigh = info;
                return true;
            }

            lastCompleted = info;
            return false;
        });
        await SendLine(process, "stop");
        await ReadUntilBestMove(process);

        await SendLine(process, "ucinewgame");
        await SendLine(process, position);
        await SendLine(process, $"go nodes {failHigh!.Value.Nodes}");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var completedDepths = output[..^2].Select(ParseSearchInfo).ToArray();
        var interrupted = ParseSearchInfo(output[^2]);
        await Assert.That(completedDepths.All(info => info is { LowerBound: false })).IsTrue();
        await Assert.That(interrupted).IsNotNull();
        await Assert.That(interrupted!.Value.Depth).IsEqualTo(lastCompleted!.Value.Depth);
        await Assert.That(interrupted.Value.LowerBound).IsTrue();
        await Assert.That(interrupted.Value.Centipawns)
            .IsGreaterThan(lastCompleted.Value.Centipawns)
            .And.IsLessThanOrEqualTo(failHigh.Value.Centipawns);
        await Assert.That(interrupted.Value.BestMove).IsEqualTo(failHigh.Value.BestMove);
        await Assert.That(output[^1]).StartsWith($"bestmove {failHigh.Value.BestMove}");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoMateOne_ReturnsCheckmatingMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, "position fen 6k1/5ppp/8/8/8/8/8/R5K1 w - - 0 1");
        await SendLine(process, "go mate 1");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(output[^1]).IsEqualTo("bestmove a1a8");
        await Assert.That(output[^2]).StartsWith("info ").And.Contains(" score mate 1 ");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments("go depth 6", "a1a2")]
    [Arguments("go depth 2 searchmoves e1f1", "e1f1")]
    public async Task UciProcess_GoOnDrawnRoot_ReturnsExpectedMove(string command, string expectedMove)
    {
        using var network = new TempFile(TestNetworks.MaterialFile());
        using var process = StartUciProcess();

        await SendLine(process, $"setoption name EvalFile value {network.Path}");
        await SendLine(process, "position fen 4k3/8/8/8/8/8/r7/R3K3 w - - 100 51");
        await SendLine(process, command);
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(bestMove.Split(' ')[1]).IsEqualTo(expectedMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments(0, 1)]
    [Arguments(100, 51)]
    public async Task UciProcess_GoWhenStalemated_ReturnsNullMove(int halfmoveClock, int fullmoveNumber)
    {
        using var process = StartUciProcess();

        await SendLine(process, $"position fen k7/8/1Q6/8/8/8/8/7K b - - {halfmoveClock} {fullmoveNumber}");
        await SendLine(process, "go depth 2");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(bestMove).IsEqualTo("bestmove 0000");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments(1, "h2h3")]
    [Arguments(1, "h2h3 a2a3")]
    [Arguments(4, "h2h3 a2a3")]
    public async Task UciProcess_GoSearchMoves_ReturnsListedMove(int threads, string moves)
    {
        using var process = StartUciProcess();

        await SendLine(process, $"setoption name Threads value {threads}");
        await SendLine(process, "position startpos");
        await SendLine(process, $"go depth 4 searchmoves {moves}");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(moves.Split(' ')).Contains(bestMove.Split(' ')[1]);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoClockWithSingleSearchMoveOnMultiMoveRoot_DoesNotStopAtFirstDepth()
    {
        using var process = StartUciProcess();

        await SendLine(process, "position fen 4k3/8/8/8/8/8/8/4K3 w - - 0 1");
        await SendLine(process, "go wtime 60000 btime 60000 depth 3 searchmoves e1d1");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(SearchDepths(output)).Contains(3);
        await Assert.That(output[^1]).IsEqualTo("bestmove e1d1");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoSearchMovesWithoutLegalMatches_WarnsAndReturnsLegalMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, "position startpos");
        await SendLine(process, "go depth 2 searchmoves e2e5");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var warningIndex = output.IndexOf("info string no legal searchmoves, searching all moves");
        await Assert.That(warningIndex).IsGreaterThanOrEqualTo(0);
        await Assert.That(warningIndex).IsLessThan(output.Count - 1);
        await AssertBestMoveLine(output[^1]);
        await Assert.That(new VeloceEngine().Game.Position.TryParseUciMove(output[^1].Split(' ')[1], out _)).IsTrue();
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_SetOptionHash_RemainsReady()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "setoption name Hash value 2048");
        await SendLine(process, "setoption name Clear Hash");
        await SendLine(process, "setoption name Ponder value true");
        await SendLine(process, "isready");
        var output = await ReadUntilOutput(process, line => line == "readyok");

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(output).IsEquivalentTo(new[] { "readyok" });
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_SetOptionUnapplied_ReportsEachBeforeReadyOk()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "setoption name Hsh value 256");
        await SendLine(process, "setoption name Hash value lots");
        await SendLine(process, "isready");
        var output = await ReadUntilOutput(process, line => line == "readyok");

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        string[] expected =
        [
            "info string unknown option: Hsh",
            "info string invalid value for Hash: lots",
            "readyok",
        ];
        await Assert.That(output).IsEquivalentTo(expected);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_SetOptionThreads_RemainsReadyAndSearches()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "setoption name Threads value 2");
        await SendLine(process, "isready");
        await ReadUntil(process, line => line == "readyok");
        await SendLine(process, "position startpos");
        await SendLine(process, "go depth 2");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoNodesPonder_HoldsBestMoveUntilStop()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos");
        await SendLine(process, "go ponder nodes 10");
        var prematureBestMove = await ReadLineMatchingWithin(
            process,
            line => line.StartsWith("bestmove ", StringComparison.Ordinal),
            TimeSpan.FromMilliseconds(300));

        await SendLine(process, "stop");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(prematureBestMove).IsNull();
        await AssertBestMoveLine(bestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoPonder_DoesNotReturnBestMoveUntilPonderHit()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos moves e2e4 e7e5");
        await SendLine(process, "go ponder wtime 60000 btime 60000");

        var prematureBestMove = await ReadLineMatchingWithin(
            process,
            line => line.StartsWith("bestmove ", StringComparison.Ordinal),
            TimeSpan.FromMilliseconds(300));

        await SendLine(process, "ponderhit");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(prematureBestMove).IsNull();
        await AssertBestMoveLine(bestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoPonderOnOnlyMove_HoldsBestMoveThenReturnsAtDepthOneAfterPonderHit()
    {
        using var process = StartUciProcess();

        await SendLine(process, $"position fen {OnlyMoveInstantDraw}");
        await SendLine(process, "go ponder wtime 60000 btime 60000");
        await AssertCappedSearchHoldsBestMove(process, cappedDepth: 1);

        await SendLine(process, "ponderhit");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertOnlyFirstDepth(output);
        await Assert.That(output[^1]).IsEqualTo("bestmove a1a2");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments(1)]
    [Arguments(4)]
    public async Task UciProcess_PonderHit_ContinuesFromTheDepthReachedWhilePondering(int threads)
    {
        using var process = StartUciProcess();

        await SendLine(process, $"setoption name Threads value {threads}");
        await SendLine(process, "position startpos moves e2e4 e7e5");
        await SendLine(process, "isready");
        await ReadUntil(process, line => line == "readyok");

        await SendLine(process, "go ponder wtime 60000 btime 60000");
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        await SendLine(process, "isready");
        var beforePonderHit = await ReadUntilOutput(process, line => line == "readyok");
        await SendLine(process, "ponderhit");
        var afterPonderHit = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var lastDepthBeforePonderHit = ExactDepths(beforePonderHit).DefaultIfEmpty().Max();
        var depthsAfterPonderHit = ExactDepths(afterPonderHit).ToArray();
        await Assert.That(beforePonderHit.Any(line => line.StartsWith("bestmove ", StringComparison.Ordinal))).IsFalse();
        await Assert.That(lastDepthBeforePonderHit).IsGreaterThan(1);
        await Assert.That(depthsAfterPonderHit).IsNotEmpty();
        await Assert.That(depthsAfterPonderHit.Min()).IsGreaterThanOrEqualTo(lastDepthBeforePonderHit);
        await AssertBestMoveLine(afterPonderHit[^1]);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoPonderStop_ReturnsBestMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos moves e2e4 e7e5");
        await SendLine(process, "go ponder wtime 60000 btime 60000");
        await Task.Delay(50);
        await SendLine(process, "stop");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoInfiniteStop_ReturnsBestMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos");
        await SendLine(process, "go infinite");
        await Task.Delay(50);
        await SendLine(process, "stop");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_RegisterLine_IsIgnored()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos");
        await SendLine(process, "go infinite");
        await Task.Delay(50);
        await SendLine(process, "register name Stop Inc");
        await SendLine(process, "isready");
        var beforeReady = await ReadUntilOutput(process, line => line == "readyok");
        await Assert.That(beforeReady.Any(line => line.StartsWith("bestmove ", StringComparison.Ordinal))).IsFalse();

        await SendLine(process, "stop");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoInfiniteOnOnlyMove_CapsDepthAndHoldsBestMoveUntilStop()
    {
        using var process = StartUciProcess();

        await SendLine(process, $"position fen {OnlyMoveInstantDraw}");
        await SendLine(process, "go infinite");
        await AssertCappedSearchHoldsBestMove(process, Negamax.MaxSearchPly);

        await SendLine(process, "stop");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var postStopDepths = SearchDepths(output).ToArray();
        await Assert.That(postStopDepths).IsNotEmpty();
        await Assert.That(postStopDepths.Max()).IsLessThanOrEqualTo(Negamax.MaxSearchPly);
        await Assert.That(output[^1]).IsEqualTo("bestmove a1a2");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_BareGo_HoldsBestMoveUntilStop()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos");
        await SendLine(process, "go");
        await ReadUntil(process, line => line.StartsWith("info depth ", StringComparison.Ordinal));
        var prematureBestMove = await ReadLineMatchingWithin(
            process,
            line => line.StartsWith("bestmove ", StringComparison.Ordinal),
            TimeSpan.FromMilliseconds(300));

        await SendLine(process, "stop");
        var bestMove = prematureBestMove ?? await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(prematureBestMove).IsNull();
        await AssertBestMoveLine(bestMove);
        await Assert.That(new VeloceEngine().Game.Position.TryParseUciMove(bestMove.Split(' ')[1], out _)).IsTrue();
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments("go")]
    [Arguments("go infinite")]
    public async Task UciProcess_GoWithoutLimitsWhenMated_HoldsBestMoveUntilStop(string command)
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position fen rnb1kbnr/pppp1ppp/8/4p3/6Pq/5P2/PPPPP2P/RNBQKBNR w KQkq - 1 3");
        await SendLine(process, command);
        var prematureBestMove = await ReadLineMatchingWithin(
            process,
            line => line.StartsWith("bestmove ", StringComparison.Ordinal),
            TimeSpan.FromMilliseconds(300));

        await SendLine(process, "stop");
        var bestMove = prematureBestMove ?? await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(prematureBestMove).IsNull();
        await Assert.That(bestMove).IsEqualTo("bestmove 0000");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_SyzygyPathAtAWonRoot_ReportsTablebaseScoreAndHitsAndPlaysAWinningMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, $"setoption name SyzygyPath value {ThreePieceTables}");
        await SendLine(process, "position fen 4k3/8/8/8/8/8/4P3/4K3 w - - 0 1");
        await SendLine(process, "go depth 4");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(Regex.IsMatch(output[^2], $"^info depth 4 seldepth \\d+ multipv 1 score cp {Score.TablebaseWin} nodes \\d+ nps \\d+ time \\d+ hashfull \\d+ tbhits 6 pv e1[df]2( |$)")).IsTrue();
        await Assert.That(Regex.IsMatch(output[^1], "^bestmove e1[df]2( |$)")).IsTrue();
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_SetOptionSyzygyPathDuringSearch_StopsTheSearchBeforeItUnloadsTheTables()
    {
        using var process = StartUciProcess();

        await SendLine(process, $"setoption name SyzygyPath value {ThreePieceTables}");
        await SendLine(process, "setoption name Threads value 4");
        await SendLine(process, "position fen 4k3/8/8/8/8/4K3/8/R6n w - - 0 1");
        await SendLine(process, "go infinite");
        await ReadUntil(process, line => Regex.IsMatch(line, "^info depth \\d+ .* tbhits [1-9]"));
        await SendLine(process, "setoption name SyzygyPath value <empty>");
        var stopped = await ReadUntilBestMove(process);
        await SendLine(process, "go depth 3");
        var output = await ReadUntilBestMove(process);

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(stopped[^1]);
        await Assert.That(output[^2]).Contains(" tbhits 0 ");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoPerft_ReturnsRootCountsAndTotalNodes()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos");
        await SendLine(process, "go perft 2");
        var output = await ReadUntilOutput(process, line => line == "Nodes searched: 400");

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(output).Contains("e2e4: 20");
        await Assert.That(output).Contains("Nodes searched: 400");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_GoInfiniteThenPerft_StopsSearchAndPrintsPerft()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos");
        await SendLine(process, "go infinite");
        await ReadUntil(process, line => line.StartsWith("info depth ", StringComparison.Ordinal));
        await SendLine(process, "go perft 1");
        var output = await ReadUntilOutput(process, line => line == "Nodes searched: 20");

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var bestMoveIndex = output.FindIndex(line => line.StartsWith("bestmove ", StringComparison.Ordinal));
        var firstRootCountIndex = output.FindIndex(line => line.EndsWith(": 1", StringComparison.Ordinal));
        await Assert.That(bestMoveIndex).IsGreaterThanOrEqualTo(0);
        await Assert.That(bestMoveIndex).IsLessThan(firstRootCountIndex);
        await Assert.That(output).Contains("Nodes searched: 20");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_StdinClosedWithoutQuit_Exits()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1));

        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_TabSeparatedTokens_ReturnsBestMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position\tstartpos");
        await SendLine(process, "go\tdepth\t2");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await AssertBestMoveLine(bestMove);
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_UnknownLeadingToken_RunsFollowingCommand()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "debug on");
        await SendLine(process, "joho isready");
        await ReadUntil(process, line => line == "readyok");

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_InvalidFen_KeepsPreviousPosition()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position fen 4k1r1/8/8/8/1P6/8/r7/7K w - - 0 1");
        await SendLine(process, "position fen garbage");
        await SendLine(process, "isready");
        var readyOutput = await ReadUntilOutput(process, line => line == "readyok");
        await SendLine(process, "go depth 1");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(readyOutput.Any(line => line.StartsWith("info string ", StringComparison.Ordinal))).IsTrue();
        await Assert.That(bestMove).IsEqualTo("bestmove b4b5");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_IllegalPositionMove_ReportsMove()
    {
        using var process = StartUciProcess();

        await SendLine(process, "uci");
        await ReadUntil(process, line => line == "uciok");

        await SendLine(process, "position startpos moves e2e4 e7e9");
        await SendLine(process, "isready");
        var output = await ReadUntilOutput(process, line => line == "readyok");

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(output.Any(line => line.StartsWith("info string ", StringComparison.Ordinal) && line.Contains("e7e9"))).IsTrue();
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_BenchCommand_KeepsCurrentPosition()
    {
        using var process = StartUciProcess();

        await SendLine(process, "position fen q3k3/8/8/8/8/8/8/R3K3 w - - 0 1");
        await SendLine(process, "bench 1");
        await ReadUntil(process, line => line.StartsWith("Bench: ", StringComparison.Ordinal));
        await SendLine(process, "go depth 1");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(bestMove.Split(' ')[1]).IsEqualTo("a1a8");
    }

    [Test]
    public async Task UciProcess_EvalAfterEvalFile_PrintsFileNetworkScore()
    {
        const string blackToMove = "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R b KQkq - 0 1";
        using var network = new TempFile(TestNetworks.ConstantEvalScaleFile());
        using var process = StartUciProcess();

        await SendLine(process, $"setoption name EvalFile value {network.Path}");
        await SendLine(process, $"position fen {blackToMove}");
        await SendLine(process, "eval");
        var evaluation = await ReadUntil(process, line => line.StartsWith("nnue ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(evaluation).IsEqualTo($"nnue {Network.EvalScale}");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_EvalFileWithWrongLength_ReportsSizeAndKeepsNetwork()
    {
        using var network = new TempFile(TestNetworks.ConstantEvalScaleFile());
        using var truncated = new TempFile(new byte[3]);
        using var process = StartUciProcess();

        await SendLine(process, $"setoption name EvalFile value {network.Path}");
        await SendLine(process, $"setoption name EvalFile value {truncated.Path}");
        await SendLine(process, "eval");
        var output = await ReadUntilOutput(process, line => line.StartsWith("nnue ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(output).Contains($"info string An NNUE file must be {Network.FileLength} bytes, but this file is 3 bytes.");
        await Assert.That(output[^1]).IsEqualTo($"nnue {Network.EvalScale}");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_D_PrintsBoardAndFen()
    {
        using var process = StartUciProcess();

        await SendLine(process, "position startpos moves e2e4");
        await SendLine(process, "d");
        var output = await ReadUntilOutput(process, line => line.StartsWith("Fen: ", StringComparison.Ordinal));

        await SendLine(process, "quit");
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(output).Contains("4| . . . . P . . . |");
        await Assert.That(output[^1]).IsEqualTo("Fen: rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1");
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    [Test]
    public async Task UciProcess_BenchArgument_PrintsBenchLineAndExits()
    {
        using var process = StartUciProcess("bench", "3");

        var output = await process.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await Assert.That(Regex.IsMatch(lines[^1], "^Bench: \\d+ nodes \\d+ nps$")).IsTrue();
        await Assert.That(lines[^2]).StartsWith("NNUE kernel: ");
        var kernel = typeof(IKernel).Assembly.GetType($"{typeof(IKernel).Namespace}.{lines[^2]["NNUE kernel: ".Length..]}");
        await Assert.That(kernel is not null && kernel != typeof(PlatformKernel) && kernel.IsAssignableTo(typeof(IKernel))).IsTrue();
        await Assert.That(process.ExitCode).IsEqualTo(0);
    }

    private static Process StartUciProcess(params string[] arguments)
    {
        return StartUciProcess(singleProcessor: false, arguments);
    }

    private static Process StartUciProcess(bool singleProcessor, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (singleProcessor)
        {
            startInfo.Environment["DOTNET_PROCESSOR_COUNT"] = "1";
        }

        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Veloce.Uci.dll"));
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start UCI process.");
    }

    private static async Task SendLine(Process process, string line)
    {
        await process.StandardInput.WriteLineAsync(line);
        await process.StandardInput.FlushAsync();
    }

    private static async Task<string> ReadUntil(Process process, Func<string, bool> predicate)
    {
        var output = await ReadUntilOutput(process, predicate);
        return output[^1];
    }

    private static async Task<string?> ReadLineMatchingWithin(Process process, Func<string, bool> predicate, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);

        try
        {
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(cts.Token);
                if (line is null) return null;
                if (predicate(line)) return line;
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<List<string>> ReadUntilOutput(Process process, Func<string, bool> predicate)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var output = new List<string>();

        try
        {
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(cts.Token);
                if (line is null) break;

                output.Add(line);
                if (predicate(line)) return output;
            }
        }
        catch (OperationCanceledException)
        {
        }

        var error = await ReadStandardError(process);
        throw new TimeoutException($"Timed out waiting for UCI output. stderr: {error}");
    }

    private static async Task<List<string>> ReadUntilBestMove(Process process)
    {
        return await ReadUntilOutput(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));
    }

    private static async Task AssertCappedSearchHoldsBestMove(Process process, int cappedDepth)
    {
        var output = await ReadUntilOutput(process, line => line.StartsWith($"info depth {cappedDepth} ", StringComparison.Ordinal)
            || line.StartsWith("bestmove ", StringComparison.Ordinal));
        await SendLine(process, "isready");
        output.AddRange(await ReadUntilOutput(process, line => line == "readyok"));

        await Assert.That(output.Any(line => line.StartsWith("bestmove ", StringComparison.Ordinal))).IsFalse();
        await Assert.That(SearchDepths(output).Max()).IsEqualTo(cappedDepth);
    }

    private static async Task AssertOnlyFirstDepth(List<string> output)
    {
        var depths = SearchDepths(output).ToArray();
        await Assert.That(depths).Contains(1);
        await Assert.That(depths.All(depth => depth == 1)).IsTrue();
        await Assert.That(output.Count(line => line.StartsWith("info ", StringComparison.Ordinal))).IsLessThanOrEqualTo(2);
    }

    private static async Task<TimeSpan> MeasureSearchCpu(Process process)
    {
        process.Refresh();
        var before = process.TotalProcessorTime;
        await SendLine(process, "go depth 1");
        var bestMove = await ReadUntil(process, line => line.StartsWith("bestmove ", StringComparison.Ordinal));
        process.Refresh();
        var cpu = process.TotalProcessorTime - before;

        await AssertBestMoveLine(bestMove);
        return cpu;
    }

    private readonly record struct SearchInfo(int Depth, int MultiPv, int Centipawns, bool LowerBound, long Nodes, string BestMove);

    private static SearchInfo? ParseSearchInfo(string line)
    {
        var match = Regex.Match(line, @"^info depth (?<depth>\d+) .* multipv (?<multipv>\d+) score cp (?<cp>-?\d+)(?<lowerbound> lowerbound)? nodes (?<nodes>\d+) .* pv (?<move>\S+)");
        return match.Success
            ? new SearchInfo(
                int.Parse(match.Groups["depth"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["multipv"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["cp"].Value, CultureInfo.InvariantCulture),
                match.Groups["lowerbound"].Success,
                long.Parse(match.Groups["nodes"].Value, CultureInfo.InvariantCulture),
                match.Groups["move"].Value)
            : null;
    }

    private static SearchInfo[][] InfoBlocks(IEnumerable<string> output, int linesPerDepth)
    {
        return [.. output.Where(line => line.StartsWith("info depth ", StringComparison.Ordinal))
            .Select(line => ParseSearchInfo(line) ?? throw new FormatException($"Unparsed info line: {line}"))
            .Chunk(linesPerDepth)];
    }

    private static IEnumerable<int> SearchDepths(IEnumerable<string> output)
    {
        return output.Where(line => line.StartsWith("info depth ", StringComparison.Ordinal))
            .Select(line => int.Parse(line.Split(' ')[2], CultureInfo.InvariantCulture));
    }

    private static IEnumerable<int> ExactDepths(IEnumerable<string> output)
    {
        return output.Select(line => Regex.Match(line, @"^info depth (\d+) seldepth \d+ multipv 1 score (cp|mate) -?\d+ nodes "))
            .Where(match => match.Success)
            .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
    }

    private static async Task AssertBestMoveLine(string bestMove)
    {
        await Assert.That(Regex.IsMatch(bestMove, BestMovePattern)).IsTrue();
    }

    private static async Task<string> ReadStandardError(Process process)
    {
        try
        {
            return await process.StandardError.ReadToEndAsync().WaitAsync(TimeSpan.FromMilliseconds(100));
        }
        catch (TimeoutException)
        {
            return "<stderr still open>";
        }
    }
}
