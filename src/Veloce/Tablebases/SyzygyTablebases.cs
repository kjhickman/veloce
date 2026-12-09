using ChessLite;
using ChessLite.Movement;
using ChessLite.Primitives;
using ChessLite.State;

namespace Veloce.Tablebases;

public sealed class SyzygyTablebases : IDisposable
{
    public const int MaxRootMoves = MaxMoves;

    private const int MaxMoves = 218;
    private const string NoPath = "<empty>";
    private const string WdlSuffix = ".rtbw";
    private const string DtzSuffix = ".rtbz";
    private const int CompleteFileSizeRemainder = 16;
    private const int NoCapture = -3;
    private const int CertainWinRank = 100_000;
    private const int WinRankUnderRule50 = CertainWinRank - 100;

    private readonly Dictionary<ulong, SyzygyTableSet> _tables = [];
    private readonly List<SyzygyTableSet> _tableSets = [];

    private SyzygyTablebases(string[] directories)
    {
        foreach (var material in SyzygyMaterial.AllTables())
        {
            if (FindCompleteFile(directories, material.Name + WdlSuffix) is not { } wdlPath)
            {
                continue;
            }

            var tables = new SyzygyTableSet(material, wdlPath, FindCompleteFile(directories, material.Name + DtzSuffix));
            _tableSets.Add(tables);
            _tables[material.Key] = tables;
            _tables[material.MirroredKey] = tables;
            MaxPieces = Math.Max(MaxPieces, material.PieceCount);
            DtzTableCount += tables.HasDtz ? 1 : 0;
        }
    }

    private enum ProbeState
    {
        ChangeSideToMove = -1,
        Failed = 0,
        Ok = 1,
        ZeroingBestMove = 2,
    }

    public int MaxPieces { get; }

    public int WdlTableCount => _tableSets.Count;

    public int DtzTableCount { get; }

    private static ReadOnlySpan<sbyte> DtzBeforeZeroing => [-1, -101, 0, 101, 1];

    public static SyzygyTablebases Load(string? syzygyPath)
    {
        var directories = string.IsNullOrWhiteSpace(syzygyPath) || syzygyPath == NoPath
            ? []
            : syzygyPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new SyzygyTablebases(directories);
    }

    public bool TryProbeWdl(Game game, out SyzygyWdl wdl)
    {
        wdl = SyzygyWdl.Draw;
        if (!Covers(game.Position))
        {
            return false;
        }

        var state = ProbeState.Ok;
        var value = ProbeWdl(game, ref state);
        if (state == ProbeState.Failed)
        {
            return false;
        }

        wdl = (SyzygyWdl)value;
        return true;
    }

    public bool TryProbeDtz(Game game, out int dtz)
    {
        dtz = 0;
        if (!Covers(game.Position))
        {
            return false;
        }

        var state = ProbeState.Ok;
        var value = ProbeDtz(game, ref state);
        if (state == ProbeState.Failed)
        {
            return false;
        }

        dtz = value;
        return true;
    }

    public SyzygyRootTables ProbeRoot(Game game, bool hasRepeated, bool useRule50, Span<SyzygyRootMove> rootMoves, out int rootMoveCount)
    {
        rootMoveCount = 0;
        if (!Covers(game.Position))
        {
            return SyzygyRootTables.None;
        }

        Span<Move> moves = stackalloc Move[MaxMoves];
        var moveCount = game.WriteLegalMoves(moves);
        if (moveCount == 0)
        {
            return SyzygyRootTables.None;
        }

        moves = moves[..moveCount];
        var tables = TryRankByDtz(game, moves, hasRepeated, useRule50, rootMoves) ? SyzygyRootTables.Dtz
            : TryRankByWdl(game, moves, useRule50, rootMoves) ? SyzygyRootTables.Wdl
            : SyzygyRootTables.None;
        rootMoveCount = tables == SyzygyRootTables.None ? 0 : moveCount;
        return tables;
    }

    public void Dispose()
    {
        foreach (var tables in _tableSets)
        {
            tables.Dispose();
        }
    }

    private static string? FindCompleteFile(string[] directories, string fileName)
    {
        foreach (var directory in directories)
        {
            var file = new FileInfo(Path.Combine(directory, fileName));
            if (file.Exists)
            {
                return (file.Length & 63) == CompleteFileSizeRemainder ? file.FullName : null;
            }
        }

        return null;
    }

    private bool Covers(Position position)
    {
        return position.CastlingRights == CastlingRights.None && position.AllPieces.Count() <= MaxPieces;
    }

    private bool TryRankByDtz(Game game, ReadOnlySpan<Move> moves, bool hasRepeated, bool useRule50, Span<SyzygyRootMove> rootMoves)
    {
        var halfmoveClock = game.Position.HalfmoveClock;
        for (var i = 0; i < moves.Length; i++)
        {
            var state = ProbeState.Ok;
            int dtz;
            game.MakeMoveUnchecked(moves[i]);
            if (game.Position.HalfmoveClock == 0)
            {
                dtz = DtzBeforeZeroing[-ProbeWdl(game, ref state) + 2];
            }
            else if (game.IsSearchRepetition(1))
            {
                dtz = 0;
            }
            else
            {
                dtz = -ProbeDtz(game, ref state);
                dtz += Math.Sign(dtz);
            }

            if (dtz == 2 && IsMate(game))
            {
                dtz = 1;
            }

            game.UndoMove();
            if (state == ProbeState.Failed)
            {
                return false;
            }

            var rank = Rank(dtz, halfmoveClock, hasRepeated);
            rootMoves[i] = new SyzygyRootMove(moves[i], Classify(rank, useRule50), dtz, rank);
        }

        return true;
    }

    private bool TryRankByWdl(Game game, ReadOnlySpan<Move> moves, bool useRule50, Span<SyzygyRootMove> rootMoves)
    {
        for (var i = 0; i < moves.Length; i++)
        {
            var state = ProbeState.Ok;
            game.MakeMoveUnchecked(moves[i]);
            var isRuleDraw = useRule50 ? game.IsSearchDraw(1) : game.IsSearchRepetition(1);
            var wdl = isRuleDraw ? 0 : -ProbeWdl(game, ref state);
            game.UndoMove();
            if (state == ProbeState.Failed)
            {
                return false;
            }

            var rank = Rank(DtzBeforeZeroing[wdl + 2], halfmoveClock: 0, hasRepeated: false);
            rootMoves[i] = new SyzygyRootMove(moves[i], Classify(rank, useRule50), Dtz: null, rank);
        }

        return true;
    }

    private static int Rank(int dtz, int halfmoveClock, bool hasRepeated)
    {
        if (dtz > 0)
        {
            return dtz + halfmoveClock <= 99 && !hasRepeated ? CertainWinRank : CertainWinRank - (dtz + halfmoveClock);
        }

        if (dtz < 0)
        {
            return -dtz * 2 + halfmoveClock < 100 ? -CertainWinRank : -CertainWinRank + (-dtz + halfmoveClock);
        }

        return 0;
    }

    private static SyzygyWdl Classify(int rank, bool useRule50)
    {
        var winRank = useRule50 ? WinRankUnderRule50 : 1;
        return rank >= winRank ? SyzygyWdl.Win
            : rank > 0 ? SyzygyWdl.CursedWin
            : rank == 0 ? SyzygyWdl.Draw
            : rank > -winRank ? SyzygyWdl.BlessedLoss
            : SyzygyWdl.Loss;
    }

    private int ProbeDtz(Game game, ref ProbeState state)
    {
        var wdl = ProbeWdl(game, ref state);
        if (state == ProbeState.Failed || wdl == 0)
        {
            return 0;
        }

        if (state == ProbeState.ZeroingBestMove)
        {
            return DtzBeforeZeroing[wdl + 2];
        }

        Span<Move> moves = stackalloc Move[MaxMoves];
        var moveCount = 0;
        if (wdl > 0)
        {
            moveCount = game.WriteLegalMoves(moves);
            for (var i = 0; i < moveCount; i++)
            {
                var move = moves[i];
                if (!IsPawnMove(move) || move.IsCapture)
                {
                    continue;
                }

                game.MakeMoveUnchecked(move);
                var value = -ProbeWdl(game, ref state);
                game.UndoMove();
                if (state == ProbeState.Failed)
                {
                    return 0;
                }

                if (value == wdl)
                {
                    return DtzBeforeZeroing[wdl + 2];
                }
            }
        }

        var dtz = ProbeDtzTable(game.Position, wdl, ref state);
        if (state != ProbeState.ChangeSideToMove)
        {
            return DtzBeforeZeroing[wdl + 2] + (wdl > 0 ? dtz : -dtz);
        }

        int best;
        if (wdl > 0)
        {
            best = int.MaxValue;
        }
        else
        {
            best = DtzBeforeZeroing[wdl + 2];
            moveCount = game.WriteLegalMoves(moves);
        }

        for (var i = 0; i < moveCount; i++)
        {
            var move = moves[i];
            if (move.IsCapture || IsPawnMove(move))
            {
                continue;
            }

            game.MakeMoveUnchecked(move);
            var value = -ProbeDtz(game, ref state);
            var mates = value == 1 && IsMate(game);
            game.UndoMove();
            if (mates)
            {
                best = 1;
            }
            else if (wdl > 0)
            {
                if (value > 0 && value + 1 < best)
                {
                    best = value + 1;
                }
            }
            else if (value - 1 < best)
            {
                best = value - 1;
            }

            if (state == ProbeState.Failed)
            {
                return 0;
            }
        }

        return best;
    }

    private int ProbeWdl(Game game, ref ProbeState state)
    {
        state = ProbeState.Ok;
        Span<Move> captures = stackalloc Move[MaxMoves];
        var captureCount = game.WriteLegalCaptures(captures);
        var bestCapture = NoCapture;
        var bestEnPassant = NoCapture;

        for (var i = 0; i < captureCount; i++)
        {
            var capture = captures[i];
            game.MakeMoveUnchecked(capture);
            var value = -ProbeCaptures(game, -2, -bestCapture, ref state);
            game.UndoMove();
            if (state == ProbeState.Failed)
            {
                return 0;
            }

            if (value <= bestCapture)
            {
                continue;
            }

            if (value == 2)
            {
                state = ProbeState.ZeroingBestMove;
                return 2;
            }

            if (capture.SpecialMoveType != SpecialMoveType.EnPassant)
            {
                bestCapture = value;
            }
            else if (value > bestEnPassant)
            {
                bestEnPassant = value;
            }
        }

        var tableValue = ProbeWdlTable(game.Position, ref state);
        if (state == ProbeState.Failed)
        {
            return 0;
        }

        if (bestEnPassant > bestCapture)
        {
            if (bestEnPassant > tableValue)
            {
                state = ProbeState.ZeroingBestMove;
                return bestEnPassant;
            }

            bestCapture = bestEnPassant;
        }

        if (bestCapture >= tableValue)
        {
            state = bestCapture > 0 ? ProbeState.ZeroingBestMove : ProbeState.Ok;
            return bestCapture;
        }

        if (bestEnPassant > NoCapture && tableValue == 0 && !game.IsInCheck() && OnlyEnPassantIsLegal(game))
        {
            state = ProbeState.ZeroingBestMove;
            return bestEnPassant;
        }

        return tableValue;
    }

    private int ProbeCaptures(Game game, int alpha, int beta, ref ProbeState state)
    {
        Span<Move> captures = stackalloc Move[MaxMoves];
        var captureCount = game.WriteLegalCaptures(captures);
        for (var i = 0; i < captureCount; i++)
        {
            game.MakeMoveUnchecked(captures[i]);
            var value = -ProbeCaptures(game, -beta, -alpha, ref state);
            game.UndoMove();
            if (state == ProbeState.Failed)
            {
                return 0;
            }

            if (value > alpha)
            {
                if (value >= beta)
                {
                    return value;
                }

                alpha = value;
            }
        }

        var tableValue = ProbeWdlTable(game.Position, ref state);
        return Math.Max(alpha, tableValue);
    }

    private int ProbeWdlTable(Position position, ref ProbeState state)
    {
        var key = SyzygyMaterial.KeyOf(position);
        if (key == 0)
        {
            return 0;
        }

        if (_tables.TryGetValue(key, out var tables) && tables.Wdl is { } table)
        {
            return table.Probe(position, key);
        }

        state = ProbeState.Failed;
        return 0;
    }

    private int ProbeDtzTable(Position position, int wdl, ref ProbeState state)
    {
        var key = SyzygyMaterial.KeyOf(position);
        if (!_tables.TryGetValue(key, out var tables) || tables.Dtz is not { } table)
        {
            state = ProbeState.Failed;
            return 0;
        }

        if (!table.TryProbe(position, key, wdl, out var dtz))
        {
            state = ProbeState.ChangeSideToMove;
        }

        return dtz;
    }

    private static bool OnlyEnPassantIsLegal(Game game)
    {
        Span<Move> moves = stackalloc Move[MaxMoves];
        var moveCount = game.WriteLegalMoves(moves);
        for (var i = 0; i < moveCount; i++)
        {
            if (moves[i].SpecialMoveType != SpecialMoveType.EnPassant)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsMate(Game game) => game.IsInCheck() && !game.HasAnyLegalMove();

    private static bool IsPawnMove(Move move) => move.PieceType is PieceType.WhitePawn or PieceType.BlackPawn;
}
