using ChessLite.Movement;
using Veloce.Engine;

namespace Veloce.Uci;

internal static class UciFormatting
{
    public static string FormatMove(Move move, bool chess960) => ChessLite.Parsing.Uci.Format(move, chess960);

    public static string FormatInfoString(string message)
    {
        return $"info string {message.ReplaceLineEndings(" ")}";
    }

    public static string[] FormatReport(SearchReport report, bool chess960)
    {
        return report switch
        {
            SearchReport.DepthCompleted completed => FormatInfoLines(completed.Result, chess960),
            SearchReport.WindowFailed failed => FormatInfoLines(failed.Result, chess960),
            SearchReport.CurrentMove(var depth, var move, var number) => [$"info depth {depth} currmove {FormatMove(move, chess960)} currmovenumber {number}"],
            SearchReport.Progress progress => [$"info {FormatNodeStatistics(progress.Nodes, progress.Elapsed, progress.HashFull, progress.TablebaseHits)}"],
            _ => throw new ArgumentOutOfRangeException(nameof(report), "Unknown search report."),
        };
    }

    public static string[] FormatInfoLines(SearchResult result, bool chess960)
    {
        var nodeStatistics = FormatNodeStatistics(result.Nodes, result.Elapsed, result.HashFull, result.TablebaseHits);

        return [.. result.Lines.Select((searchLine, index) =>
        {
            var line = $"info depth {result.Depth} seldepth {result.SelectiveDepth} multipv {index + 1} score {FormatScore(searchLine.Score)} {nodeStatistics}";

            return searchLine.PrincipalVariation.Length > 0
                ? $"{line} pv {string.Join(' ', searchLine.PrincipalVariation.Select(move => FormatMove(move, chess960)))}"
                : line;
        })];
    }

    public static string FormatBestMove(SearchResult result, bool chess960)
    {
        return result.PrincipalVariation switch
        {
            [] => "bestmove 0000",
            [var bestMove] => $"bestmove {FormatMove(bestMove, chess960)}",
            [var bestMove, var ponderMove, ..] => $"bestmove {FormatMove(bestMove, chess960)} ponder {FormatMove(ponderMove, chess960)}",
        };
    }

    private static string FormatNodeStatistics(long nodes, TimeSpan elapsed, int hashFull, long tablebaseHits)
    {
        var elapsedMilliseconds = (long)elapsed.TotalMilliseconds;
        var nodesPerSecond = elapsedMilliseconds > 0 ? nodes * 1000 / elapsedMilliseconds : nodes;
        return $"nodes {nodes} nps {nodesPerSecond} time {elapsedMilliseconds} hashfull {hashFull} tbhits {tablebaseHits}";
    }

    private static string FormatScore(Score score)
    {
        var formattedScore = score.MateIn is { } mateIn ? $"mate {mateIn}" : $"cp {score.Value}";
        return score.Bound switch
        {
            ScoreBound.Exact => formattedScore,
            ScoreBound.Lower => $"{formattedScore} lowerbound",
            ScoreBound.Upper => $"{formattedScore} upperbound",
            _ => throw new ArgumentOutOfRangeException(nameof(score), "Unknown score bound."),
        };
    }
}
