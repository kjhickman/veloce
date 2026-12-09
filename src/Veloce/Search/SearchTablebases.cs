using ChessLite;
using ChessLite.Movement;
using ChessLite.Primitives;
using Veloce.Engine;
using Veloce.Tablebases;

namespace Veloce.Search;

internal sealed class SearchTablebases
{
    public static readonly SearchTablebases None = new([], null);

    private readonly SyzygyRootMove[] _rootMoves;

    private SearchTablebases(SyzygyRootMove[] rootMoves, SyzygyProbing? inSearch)
    {
        _rootMoves = rootMoves;
        InSearch = inSearch;
    }

    public SyzygyProbing? InSearch { get; }

    public int RootHits => _rootMoves.Length;

    public static SearchTablebases At(Game root, SyzygyProbing? probing)
    {
        if (probing is null)
        {
            return None;
        }

        var position = root.Position;
        if (position.AllPieces.Count() > probing.PieceLimit || position.CastlingRights != CastlingRights.None)
        {
            return new SearchTablebases([], probing);
        }

        var rootMoves = new SyzygyRootMove[SyzygyTablebases.MaxRootMoves];
        var tables = probing.Tables.ProbeRoot(root, HasRepeatedSinceLastIrreversibleMove(root), probing.UseRule50, rootMoves, out var rootMoveCount);
        if (tables == SyzygyRootTables.None)
        {
            return new SearchTablebases([], probing);
        }

        Array.Resize(ref rootMoves, rootMoveCount);
        var winsWithoutDtz = tables == SyzygyRootTables.Wdl && rootMoves.MaxBy(rootMove => rootMove.Rank).Wdl > SyzygyWdl.Draw;
        return new SearchTablebases(rootMoves, winsWithoutDtz ? probing : null);
    }

    public void SortBestFirst(Span<Move> moves)
    {
        if (_rootMoves.Length == 0)
        {
            return;
        }

        for (var i = 1; i < moves.Length; i++)
        {
            var move = moves[i];
            var rank = RankOf(move);
            var insertAt = i;
            while (insertAt > 0 && RankOf(moves[insertAt - 1]) < rank)
            {
                moves[insertAt] = moves[insertAt - 1];
                insertAt--;
            }

            moves[insertAt] = move;
        }
    }

    public int BestRankCount(ReadOnlySpan<Move> movesBestFirst)
    {
        if (_rootMoves.Length == 0)
        {
            return movesBestFirst.Length;
        }

        var bestRank = RankOf(movesBestFirst[0]);
        var count = 1;
        while (count < movesBestFirst.Length && RankOf(movesBestFirst[count]) == bestRank)
        {
            count++;
        }

        return count;
    }

    public SearchLine[] SortedBestFirst(List<SearchLine> lines) =>
        [.. lines.OrderByDescending(line => RankOf(line.PrincipalVariation[0])).ThenByDescending(line => line.Score.Value)];

    public SearchLine[] Reported(SearchLine[] lines)
    {
        return _rootMoves.Length == 0 ? lines : [.. lines.Select(line => line with { Score = Reported(line) })];
    }

    private Score Reported(SearchLine line)
    {
        if (line.Score.MateIn is not null || line.PrincipalVariation.Length == 0)
        {
            return line.Score;
        }

        return new Score(Find(line.PrincipalVariation[0]).Wdl switch
        {
            SyzygyWdl.Win => Score.TablebaseWin,
            SyzygyWdl.Loss => -Score.TablebaseWin,
            _ => 0,
        });
    }

    private int RankOf(Move move) => Find(move).Rank;

    private SyzygyRootMove Find(Move move)
    {
        foreach (var rootMove in _rootMoves)
        {
            if (rootMove.Move == move)
            {
                return rootMove;
            }
        }

        return default;
    }

    private static bool HasRepeatedSinceLastIrreversibleMove(Game root)
    {
        var history = root.Clone();
        var movesPlayed = history.GetMoveHistory().Count();
        while (true)
        {
            if (history.GetRepetitionCount() > 1)
            {
                return true;
            }

            if (history.Position.HalfmoveClock == 0 || movesPlayed-- == 0)
            {
                return false;
            }

            history.UndoMove();
        }
    }
}
