using ChessLite;
using ChessLite.Movement;
using Veloce.Engine;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class RootMoves
{
    private readonly Move[] _moves;
    private readonly SearchTablebases _tablebases;

    private RootMoves(Move[] moves, int legalCount, int multiPv, SearchTablebases tablebases, int threadNumber)
    {
        _moves = moves;
        _tablebases = tablebases;
        LegalCount = legalCount;
        LineCount = Math.Clamp(multiPv, 1, moves.Length);
        FallbackMove = moves[0];
        DiversifiedMove = threadNumber == 0 ? Move.NullMove : moves[threadNumber % moves.Length];
    }

    public int LegalCount { get; }

    public int LineCount { get; }

    public bool CoversEveryLegalMove => _moves.Length == LegalCount;

    public Move FallbackMove { get; }

    public Move DiversifiedMove { get; }

    public static RootMoves? Generate(Game game, SearchLimits limits, SearchTablebases tablebases, int threadNumber)
    {
        Span<Move> buffer = stackalloc Move[218];
        var legalMoves = buffer[..game.WriteLegalMoves(buffer)].ToArray();
        if (legalMoves.Length == 0)
        {
            return null;
        }

        var searchMoves = limits.SearchMoves is { } allowed ? legalMoves.Where(move => allowed.Contains(move)).ToArray() : [];
        var moves = searchMoves.Length > 0 ? searchMoves : legalMoves;
        SortBestFirst(moves, tablebases);
        return new RootMoves(moves, legalMoves.Length, limits.MultiPv, tablebases, threadNumber);
    }

    public Move Find(CompactMove move) => move.FindMatchingMove(_moves, _moves.Length);

    public Span<Move> CandidatesAfter(ReadOnlySpan<SearchLine> earlierLines)
    {
        for (var slot = 0; slot < earlierLines.Length; slot++)
        {
            var remaining = _moves.AsSpan(slot);
            var index = remaining.IndexOf(earlierLines[slot].PrincipalVariation[0]);
            (remaining[0], remaining[index]) = (remaining[index], remaining[0]);
        }

        var untaken = _moves.AsSpan(earlierLines.Length);
        return untaken[..BestRankCount(untaken)];
    }

    private static void SortBestFirst(Span<Move> moves, SearchTablebases tablebases)
    {
        if (tablebases.RootHits == 0)
        {
            return;
        }

        for (var i = 1; i < moves.Length; i++)
        {
            var move = moves[i];
            var rank = tablebases.RankOf(move);
            var insertAt = i;
            while (insertAt > 0 && tablebases.RankOf(moves[insertAt - 1]) < rank)
            {
                moves[insertAt] = moves[insertAt - 1];
                insertAt--;
            }

            moves[insertAt] = move;
        }
    }

    private int BestRankCount(ReadOnlySpan<Move> movesBestFirst)
    {
        if (_tablebases.RootHits == 0)
        {
            return movesBestFirst.Length;
        }

        var bestRank = _tablebases.RankOf(movesBestFirst[0]);
        var count = 1;
        while (count < movesBestFirst.Length && _tablebases.RankOf(movesBestFirst[count]) == bestRank)
        {
            count++;
        }

        return count;
    }
}
