using ChessLite.Movement;
using ChessLite.Primitives;
using Veloce.Engine;

namespace Veloce.Uci;

public static class UciFormatting
{
    private const int MateScore = 100_000;
    private const int MateThreshold = MateScore - 1_000;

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

    public static string FormatInfo(SearchResult result)
    {
        var elapsedMilliseconds = (long)result.Elapsed.TotalMilliseconds;
        var nodesPerSecond = elapsedMilliseconds > 0 ? result.Nodes * 1000 / elapsedMilliseconds : result.Nodes;
        var line = $"info depth {result.Depth} seldepth {result.SelectiveDepth} multipv 1 score {FormatScore(result.Score)} nodes {result.Nodes} nps {nodesPerSecond} time {elapsedMilliseconds} hashfull {result.HashFull}";

        return result.PrincipalVariation.Length > 0
            ? $"{line} pv {string.Join(' ', result.PrincipalVariation.Select(FormatMove))}"
            : line;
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

    private static string FormatScore(int score)
    {
        if (score > MateThreshold)
        {
            return $"mate {(MateScore - score + 1) / 2}";
        }

        if (score < -MateThreshold)
        {
            return $"mate {-((MateScore + score + 1) / 2)}";
        }

        return $"cp {score}";
    }
}
