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
            _ => throw new ArgumentOutOfRangeException(nameof(report), "Unknown search report."),
        };
    }

    public static string[] FormatInfoLines(SearchResult result)
    {
        var elapsedMilliseconds = (long)result.Elapsed.TotalMilliseconds;
        var nodesPerSecond = elapsedMilliseconds > 0 ? result.Nodes * 1000 / elapsedMilliseconds : result.Nodes;

        return [.. result.Lines.Select((searchLine, index) =>
        {
            var line = $"info depth {result.Depth} seldepth {result.SelectiveDepth} multipv {index + 1} score {FormatScore(searchLine.Score)} nodes {result.Nodes} nps {nodesPerSecond} time {elapsedMilliseconds} hashfull {result.HashFull}";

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
