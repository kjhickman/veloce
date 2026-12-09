using ChessLite.Movement;
using ChessLite.Primitives;
using Veloce.Engine;

namespace Veloce.Uci;

public static class UciFormatting
{
    public static string FormatMove(Move move)
    {
        if (move == Move.NullMove)
        {
            return "0000";
        }

        var promotion = move.PromotedPieceType switch
        {
            PromotedPieceType.None => string.Empty,
            PromotedPieceType.Knight => "n",
            PromotedPieceType.Bishop => "b",
            PromotedPieceType.Rook => "r",
            PromotedPieceType.Queen => "q",
            _ => throw new ArgumentOutOfRangeException(nameof(move), "Unknown promotion piece."),
        };

        return $"{move.From}{move.To}{promotion}";
    }

    public static string FormatInfoString(string message)
    {
        return $"info string {message.ReplaceLineEndings(" ")}";
    }

    public static string[] FormatReport(SearchReport report)
    {
        return report switch
        {
            SearchReport.DepthCompleted completed => FormatInfoLines(completed.Result),
            SearchReport.WindowFailed failed => FormatInfoLines(failed.Result),
            SearchReport.CurrentMove(var depth, var move, var number) => [$"info depth {depth} currmove {FormatMove(move)} currmovenumber {number}"],
            SearchReport.Progress progress => [$"info {FormatNodeStatistics(progress.Nodes, progress.Elapsed, progress.HashFull, progress.TablebaseHits)}"],
            _ => throw new ArgumentOutOfRangeException(nameof(report), "Unknown search report."),
        };
    }

    public static string[] FormatInfoLines(SearchResult result)
    {
        var nodeStatistics = FormatNodeStatistics(result.Nodes, result.Elapsed, result.HashFull, result.TablebaseHits);

        return [.. result.Lines.Select((searchLine, index) =>
        {
            var line = $"info depth {result.Depth} seldepth {result.SelectiveDepth} multipv {index + 1} score {FormatScore(searchLine.Score)} {nodeStatistics}";

            return searchLine.PrincipalVariation.Length > 0
                ? $"{line} pv {string.Join(' ', searchLine.PrincipalVariation.Select(FormatMove))}"
                : line;
        })];
    }

    public static string FormatBestMove(SearchResult result)
    {
        return result.PrincipalVariation switch
        {
            [] => "bestmove 0000",
            [var bestMove] => $"bestmove {FormatMove(bestMove)}",
            [var bestMove, var ponderMove, ..] => $"bestmove {FormatMove(bestMove)} ponder {FormatMove(ponderMove)}",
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
