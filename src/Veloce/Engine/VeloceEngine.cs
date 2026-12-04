using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.State;
using Veloce.Search;

namespace Veloce.Engine;

public class VeloceEngine
{
    public const int DefaultBenchDepth = 7;

    private readonly LazySmpSearch _search = new();
    private Game _game = new();

    public SearchResult FindBestMove(
        SearchSettings? settings = null,
        Action<SearchInfo>? searchInfo = null,
        CancellationToken cancellationToken = default)
    {
        return _search.FindBestMove(_game, settings ?? SearchSettings.Default, searchInfo, cancellationToken);
    }

    public void SetHashSize(int megabytes)
    {
        _search.SetHashSize(megabytes);
    }

    public void ClearHash()
    {
        _search.ClearHash();
    }

    public int HashFull => _search.HashFull;

    public void SetThreadCount(int threadCount)
    {
        _search.SetThreadCount(threadCount);
    }

    public static int MaximumThreadCount => LazySmpSearch.MaximumThreadCount;

    public bool WhiteToMove => _game.Position.WhiteToMove;

    public void MakeMove(Move move)
    {
        _game.MakeMove(move);
    }

    public void MakeUciMove(string uciMove)
    {
        _game.MakeUciMove(uciMove);
    }

    public void NewGame()
    {
        _game = new Game();
        _search.ClearHash();
    }

    public void SetPosition(Position position)
    {
        _game.ResetPosition(position);
    }

    public int WriteLegalMoves(Span<Move> moves)
    {
        return _game.WriteLegalMoves(moves);
    }

    public BenchResult Bench(int depth = DefaultBenchDepth)
    {
        var threadCount = _search.ThreadCount;
        _search.SetThreadCount(1);
        long nodes = 0;
        var elapsed = TimeSpan.Zero;

        try
        {
            foreach (var fen in BenchPositions.Fens)
            {
                NewGame();
                SetPosition(Fen.Parse(fen));
                var result = FindBestMove(SearchSettings.DepthLimited(depth));
                nodes += result.Nodes;
                elapsed += result.Elapsed;
            }
        }
        finally
        {
            _search.SetThreadCount(threadCount);
        }

        return new BenchResult(nodes, elapsed);
    }

    public long Perft(int depth, Action<Move, long>? rootMoveCount = null)
    {
        if (depth <= 0)
        {
            return 1;
        }

        Span<Move> moves = stackalloc Move[218];
        var moveCount = _game.WriteLegalMoves(moves);
        long nodes = 0;

        for (var i = 0; i < moveCount; i++)
        {
            var move = moves[i];
            _game.MakeMove(move);
            long moveNodes;
            try
            {
                moveNodes = CountPerftNodes(depth - 1);
            }
            finally
            {
                _game.UndoMove();
            }

            nodes += moveNodes;
            rootMoveCount?.Invoke(move, moveNodes);
        }

        return nodes;
    }

    private long CountPerftNodes(int depth)
    {
        if (depth == 0)
        {
            return 1;
        }

        Span<Move> moves = stackalloc Move[218];
        var moveCount = _game.WriteLegalMoves(moves);
        if (depth == 1)
        {
            return moveCount;
        }

        long nodes = 0;
        for (var i = 0; i < moveCount; i++)
        {
            _game.MakeMove(moves[i]);
            try
            {
                nodes += CountPerftNodes(depth - 1);
            }
            finally
            {
                _game.UndoMove();
            }
        }

        return nodes;
    }
}
