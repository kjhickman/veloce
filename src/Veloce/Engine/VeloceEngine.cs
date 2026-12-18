using System.Collections.Immutable;
using ChessLite;
using ChessLite.Movement;
using ChessLite.Parsing;
using ChessLite.State;
using ChessLite.Syzygy;
using Veloce.Evaluation.Nnue;
using Veloce.Search;

namespace Veloce.Engine;

public class VeloceEngine
{
    public const int DefaultBenchDepth = 7;
    public const int DefaultSyzygyProbeDepth = 1;
    public const int MaximumSyzygyProbeDepth = 100;
    public const int DefaultSyzygyProbeLimit = 7;
    public const int MaximumSyzygyProbeLimit = 7;

    private readonly LazySmpSearch _search = new();
    private Game _game = new();
    private Network _network = Network.Embedded;
    private SyzygyTablebases? _tablebases;
    private int _syzygyProbeDepth = DefaultSyzygyProbeDepth;
    private int _syzygyProbeLimit = DefaultSyzygyProbeLimit;
    private bool _syzygy50MoveRule = true;

    public SearchResult FindBestMove(
        SearchLimits limits,
        SearchReporting? reporting = null,
        CancellationToken cancellationToken = default)
    {
        return RunSearch(limits, reporting, cancellationToken, ponderHit: null);
    }

    public SearchResult Ponder(
        SearchLimits limits,
        CancellationToken ponderHit,
        SearchReporting? reporting = null,
        CancellationToken cancellationToken = default)
    {
        return RunSearch(limits, reporting, cancellationToken, ponderHit);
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

    public static string NnueKernel => PlatformKernel.Name;

    public static ImmutableArray<TunableParameter> TunableParameters => SearchParameters.Declared;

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

    public void SetSyzygyPath(string? path)
    {
        var previous = _tablebases;
        _tablebases = SyzygyTablebases.Load(path);
        previous?.Dispose();
    }

    public void SetSyzygyProbeDepth(int depth)
    {
        _syzygyProbeDepth = depth;
    }

    public void SetSyzygyProbeLimit(int pieces)
    {
        _syzygyProbeLimit = pieces;
    }

    public void SetSyzygy50MoveRule(bool enabled)
    {
        _syzygy50MoveRule = enabled;
    }

    public int Evaluate()
    {
        var position = _game.Position;
        var accumulators = new AccumulatorStack<PlatformKernel>(_network, capacity: 1);
        accumulators.Refresh(position);
        return accumulators.Evaluate(0, position);
    }

    public (string Board, string Fen) Display()
    {
        return (_game.Position.ToString(), Fen.Format(_game));
    }

    public bool WhiteToMove => _game.Position.SideToMove == PlayerColor.White;

    public bool Chess960 { get; set; }

    public bool TryParseUciMove(ReadOnlySpan<char> uciMove, out Move move)
    {
        return _game.TryParseUciMove(uciMove, Chess960, out move);
    }

    public bool TryMakeUciMove(ReadOnlySpan<char> uciMove)
    {
        if (!_game.TryParseUciMove(uciMove, Chess960, out var move))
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

        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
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

    private SearchResult RunSearch(SearchLimits limits, SearchReporting? reporting, CancellationToken cancellationToken, CancellationToken? ponderHit)
    {
        var probing = _tablebases is { MaxPieces: > 0 } tables && _syzygyProbeLimit > 0
            ? new SyzygyProbing(tables, _syzygyProbeDepth, _syzygyProbeLimit, _syzygy50MoveRule)
            : null;
        return _search.FindBestMove(_game, _network, limits, probing, reporting, cancellationToken, ponderHit);
    }

    private long CountPerftNodes(int depth)
    {
        if (depth == 0)
        {
            return 1;
        }

        Span<Move> moves = stackalloc Move[Move.MaxLegalMoves];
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
