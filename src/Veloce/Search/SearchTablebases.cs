using ChessLite;
using ChessLite.Movement;
using ChessLite.Syzygy;
using Veloce.Engine;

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

        if (root.Position.AllPieces.Count() > probing.PieceLimit)
        {
            return new SearchTablebases([], probing);
        }

        var rootMoves = new SyzygyRootMove[SyzygyTablebases.MaxRootMoves];
        var tables = probing.Tables.ProbeRoot(root, root.HasRepeatedPosition(), probing.UseRule50, rootMoves, out var rootMoveCount);
        if (tables == SyzygyRootTables.None)
        {
            return new SearchTablebases([], probing);
        }

        Array.Resize(ref rootMoves, rootMoveCount);
        var winsWithoutDtz = tables == SyzygyRootTables.Wdl && rootMoves.MaxBy(rootMove => rootMove.Rank).Wdl > SyzygyWdl.Draw;
        return new SearchTablebases(rootMoves, winsWithoutDtz ? probing : null);
    }

    public SearchLine[] SortedBestFirst(IEnumerable<SearchLine> lines) =>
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

    public int RankOf(Move move) => Find(move).Rank;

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
}
