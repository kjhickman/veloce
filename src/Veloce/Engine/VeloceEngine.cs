using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.State;
using Veloce.Evaluation.Nnue;
using Veloce.Search;

namespace Veloce.Engine;

public class VeloceEngine
{
    public const int DefaultBenchDepth = 7;

    private readonly LazySmpSearch _search = new();
    private Game _game = new();
    private Network _network = Network.Embedded;

    public SearchResult FindBestMove(
        SearchLimits limits,
        Action<SearchResult>? onDepthCompleted = null,
        CancellationToken cancellationToken = default)
    {
        return _search.FindBestMove(_game, _network, limits, onDepthCompleted, cancellationToken);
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

    public void LoadNetwork(string? path)
    {
        if (path is null)
        {
            _network = Network.Embedded;
            return;
        }

        using var file = File.OpenRead(path);
        _network = Network.Load(file);
    }

    public int Evaluate()
    {
        var position = _game.Position;
        var accumulators = new AccumulatorStack<PlatformKernel>(_network, capacity: 1);
        accumulators.Refresh(position);
        return accumulators.Evaluate(0, position.WhiteToMove);
    }

    public (string Board, string Fen) Display()
    {
        return (_game.Position.ToString(), Fen.Format(_game));
    }

    public bool WhiteToMove => _game.Position.WhiteToMove;

    public bool TryParseUciMove(ReadOnlySpan<char> uciMove, out Move move)
    {
        return _game.TryParseUciMove(uciMove, out move);
    }

    public bool TryMakeUciMove(ReadOnlySpan<char> uciMove)
    {
        if (!_game.TryParseUciMove(uciMove, out var move))
        {
            return false;
        }

        _game.MakeMoveUnchecked(move);
        return true;
    }

    public void NewGame()
    {
        _game = new Game();
        _search.ClearHash();
        _search.ClearHistory();
    }

    public void SetPosition(Position position)
    {
        _game.ResetPosition(position);
    }

    public int WriteLegalMoves(Span<Move> moves)
    {
        return _game.WriteLegalMoves(moves);
    }

    public static BenchResult Bench(int depth = DefaultBenchDepth)
    {
        var engine = new VeloceEngine();
        long nodes = 0;
        var elapsed = TimeSpan.Zero;

        foreach (var fen in BenchPositions.Fens)
        {
            engine.NewGame();
            engine.SetPosition(Fen.Parse(fen));
            var result = engine.FindBestMove(new SearchLimits(Depth: depth));
            nodes += result.Nodes;
            elapsed += result.Elapsed;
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
