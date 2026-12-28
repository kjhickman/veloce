using ChessLite;
using ChessLite.Uci;
using Veloce.Engine;

namespace Veloce.Uci;

internal static class UciFormatting
{
    public static string FormatMove(Move move, bool chess960) => ChessLite.Parsing.Uci.Format(move, chess960);

    public static UciMessage.Info[] FormatReport(SearchReport report, bool chess960)
    {
        return report switch
        {
            SearchReport.DepthCompleted completed => FormatInfoLines(completed.Result, chess960),
            SearchReport.WindowFailed failed => FormatInfoLines(failed.Result, chess960),
            SearchReport.CurrentMove(var depth, var move, var number) => [new() { Depth = depth, CurrentMove = FormatMove(move, chess960), CurrentMoveNumber = number }],
            SearchReport.Progress progress => [FormatNodeStatistics(progress.Nodes, progress.Elapsed, progress.HashFull, progress.TablebaseHits)],
            _ => throw new ArgumentOutOfRangeException(nameof(report), "Unknown search report."),
        };
    }

    public static UciMessage.Info[] FormatInfoLines(SearchResult result, bool chess960)
    {
        var nodeStatistics = FormatNodeStatistics(result.Nodes, result.Elapsed, result.HashFull, result.TablebaseHits);

        return [.. result.Lines.Select((searchLine, index) => nodeStatistics with
        {
            Depth = result.Depth,
            SelectiveDepth = result.SelectiveDepth,
            MultiPv = index + 1,
            Score = FormatScore(searchLine.Score),
            Pv = [.. searchLine.PrincipalVariation.Select(move => FormatMove(move, chess960))],
        })];
    }

    public static UciMessage.BestMove FormatBestMove(SearchResult result, bool chess960)
    {
        return result.PrincipalVariation switch
        {
            [] => new("0000"),
            [var bestMove] => new(FormatMove(bestMove, chess960)),
            [var bestMove, var ponderMove, ..] => new(FormatMove(bestMove, chess960), FormatMove(ponderMove, chess960)),
        };
    }

    private static UciMessage.Info FormatNodeStatistics(long nodes, TimeSpan elapsed, int hashFull, long tablebaseHits)
    {
        var elapsedMilliseconds = (long)elapsed.TotalMilliseconds;
        return new()
        {
            Nodes = nodes,
            NodesPerSecond = elapsedMilliseconds > 0 ? nodes * 1000 / elapsedMilliseconds : nodes,
            Time = elapsed,
            HashFull = hashFull,
            TablebaseHits = tablebaseHits,
        };
    }

    private static UciScore FormatScore(Score score)
    {
        var bound = score.Bound switch
        {
            ScoreBound.Exact => UciBound.Exact,
            ScoreBound.Lower => UciBound.Lower,
            ScoreBound.Upper => UciBound.Upper,
            _ => throw new ArgumentOutOfRangeException(nameof(score), "Unknown score bound."),
        };
        return score.MateIn is { } mateIn ? UciScore.MateIn(mateIn, bound) : UciScore.Centipawns(score.Value, bound);
    }
}
