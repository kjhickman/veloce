using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ChessLite;
using Veloce.Search.Transposition;

namespace Veloce.Search;

[StructLayout(LayoutKind.Explicit)]
internal struct ScoredMove
{
    [FieldOffset(0)]
    public Move Move;

    [FieldOffset(4)]
    public int Score;
}

internal ref struct MovePicker
{
    public const int Capacity = Move.MaxLegalMoves;

    private const int PendingCaptureFloor = 0;
    private const int PendingQuietPromotionScore = -100_000;
    private const int Removed = int.MinValue;
    private const int WinningToLosing = MoveOrderer.LosingCaptureOrderingBaseScore - MoveOrderer.CaptureOrderingBaseScore;

    private readonly Game _game;
    private readonly QuietHistory? _history;
    private readonly PlyStack _plies;
    private readonly Span<ScoredMove> _moves;
    private readonly Move _tableMove;
    private readonly int _ply;
    private readonly Mode _mode;
    private Stage _stage;
    private Move _primaryKiller;
    private Move _secondaryKiller;
    private int _next;
    private int _end;

    private MovePicker(Game game, QuietHistory? history, PlyStack plies, Span<ScoredMove> buffer, Move tableMove, int ply, Mode mode)
    {
        _game = game;
        _history = history;
        _plies = plies;
        _moves = buffer[..Capacity];
        _tableMove = tableMove;
        _ply = ply;
        _mode = mode;
        _stage = tableMove == Move.NullMove ? Stage.GenerateTactical : Stage.TableMove;
        _primaryKiller = Move.NullMove;
        _secondaryKiller = Move.NullMove;
        _next = 0;
        _end = 0;
        PickedCount = 0;
    }

    private enum Mode : byte
    {
        Search,
        Evasions,
        Captures,
    }

    private enum Stage : byte
    {
        Done = 0,
        TableMove,
        GenerateTactical,
        WinningTactical,
        PrimaryKiller,
        SecondaryKiller,
        GenerateQuiet,
        Remaining,
    }

    public int PickedCount { get; private set; }

    public static MovePicker ForSearch(Game game, QuietHistory history, PlyStack plies, Span<ScoredMove> buffer, Move tableMove, int ply) =>
        new(game, history, plies, buffer, tableMove, ply, Mode.Search);

    public static MovePicker ForQuiescence(Game game, Span<ScoredMove> buffer, bool inCheck) =>
        new(game, history: null, plies: default, buffer, Move.NullMove, ply: 0, inCheck ? Mode.Evasions : Mode.Captures);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryPick(out Move move)
    {
        if (_stage == Stage.TableMove)
        {
            _stage = Stage.GenerateTactical;
            move = _tableMove;
        }
        else if (!TryPickStaged(out move))
        {
            return false;
        }

        PickedCount++;
        return true;
    }

    internal static int IndexOfFirstMax(ReadOnlySpan<ScoredMove> moves)
    {
        var packed = MemoryMarshal.Cast<ScoredMove, long>(moves);
        if (!Vector128.IsHardwareAccelerated || packed.Length < Vector128<long>.Count)
        {
            var bestIndex = 0;
            var bestScore = moves[0].Score;
            for (var i = 1; i < moves.Length; i++)
            {
                var score = moves[i].Score;
                bestIndex = score > bestScore ? i : bestIndex;
                bestScore = Math.Max(score, bestScore);
            }

            return bestIndex;
        }

        ref var first = ref MemoryMarshal.GetReference(packed);
        var lastOffset = (nuint)(packed.Length - Vector128<long>.Count);
        var max = Vector128.LoadUnsafe(ref first, lastOffset);
        for (nuint offset = 0; offset < lastOffset; offset += (nuint)Vector128<long>.Count)
        {
            max = Vector128.Max(max, Vector128.LoadUnsafe(ref first, offset));
        }

        var best = (int)(Math.Max(max[0], max[1]) >> 32);
        var index = 0;
        while (moves[index].Score != best)
        {
            index++;
        }

        return index;
    }

    private bool TryPickStaged(out Move move)
    {
        while (true)
        {
            switch (_stage)
            {
                case Stage.GenerateTactical:
                    AppendTactical();
                    _stage = Stage.WinningTactical;
                    break;

                case Stage.WinningTactical:
                    if (TryPickWinningTactical(out move))
                    {
                        return true;
                    }

                    _stage = _mode switch
                    {
                        Mode.Search => Stage.PrimaryKiller,
                        Mode.Evasions => Stage.GenerateQuiet,
                        _ => Stage.Done,
                    };
                    break;

                case Stage.PrimaryKiller:
                    _stage = Stage.SecondaryKiller;
                    if (TryResolveKiller(_plies[_ply].PrimaryKiller, out move))
                    {
                        _primaryKiller = move;
                        return true;
                    }

                    break;

                case Stage.SecondaryKiller:
                    _stage = Stage.GenerateQuiet;
                    if (TryResolveKiller(_plies[_ply].SecondaryKiller, out move))
                    {
                        _secondaryKiller = move;
                        return true;
                    }

                    break;

                case Stage.GenerateQuiet:
                    AppendQuiets();
                    _stage = Stage.Remaining;
                    break;

                case Stage.Remaining:
                    if (TryPickRemaining(out move))
                    {
                        return true;
                    }

                    _stage = Stage.Done;
                    break;

                default:
                    move = Move.NullMove;
                    return false;
            }
        }
    }

    private void AppendTactical()
    {
        var raw = MemoryMarshal.Cast<ScoredMove, Move>(_moves);
        var count = _mode == Mode.Captures ? _game.Position.WriteLegalCaptures(raw) : _game.Position.WriteLegalTacticalMoves(raw);
        for (var i = count - 1; i >= 0; i--)
        {
            var move = raw[i];
            _moves[i] = new ScoredMove { Move = move, Score = ScoreTactical(move) };
        }

        _end = count;
    }

    private void AppendQuiets()
    {
        var (previous, beforePrevious) = _history is null ? (PieceTo.None, PieceTo.None) : _plies.PreviousMoves(_ply);
        for (var i = _next; i < _end; i++)
        {
            ref var entry = ref _moves[i];
            if (entry.Score == PendingQuietPromotionScore)
            {
                entry.Score = ScoreQuiet(entry.Move, previous, beforePrevious);
            }
        }

        var start = _end;
        var raw = MemoryMarshal.Cast<ScoredMove, Move>(_moves[start..]);
        var count = _game.Position.WriteLegalQuietMoves(raw);
        for (var i = count - 1; i >= 0; i--)
        {
            var move = raw[i];
            _moves[start + i] = new ScoredMove { Move = move, Score = ScoreQuiet(move, previous, beforePrevious) };
        }

        _end = start + count;
    }

    private readonly int ScoreTactical(Move move)
    {
        if (move == _tableMove)
        {
            return Removed;
        }

        return move.IsCapture
            ? MoveOrderer.CaptureOrderingBaseScore + MoveOrderer.CaptureScore(move)
            : PendingQuietPromotionScore;
    }

    private readonly int ScoreQuiet(Move move, PieceTo previous, PieceTo beforePrevious)
    {
        if (move == _tableMove || move == _primaryKiller || move == _secondaryKiller)
        {
            return Removed;
        }

        return _history is null ? 0 : _history.Score(move, previous, beforePrevious);
    }

    private bool TryPickWinningTactical(out Move move)
    {
        while (_next < _end)
        {
            var best = _next + IndexOfFirstMax(_moves[_next.._end]);
            ref var candidate = ref _moves[best];
            if (candidate.Score < PendingCaptureFloor)
            {
                break;
            }

            if (StaticExchange.SeeGe(_game.Position, candidate.Move, 0))
            {
                move = Take(best);
                return true;
            }

            candidate.Score += WinningToLosing;
        }

        move = Move.NullMove;
        return false;
    }

    private readonly bool TryResolveKiller(CompactMove killer, out Move move)
    {
        move = killer == new CompactMove(_tableMove) ? Move.NullMove : killer.FindLegalMove(_game);
        return move != Move.NullMove && !move.IsCapture;
    }

    private bool TryPickRemaining(out Move move)
    {
        if (_next < _end)
        {
            var best = _next + IndexOfFirstMax(_moves[_next.._end]);
            if (_moves[best].Score != Removed)
            {
                move = Take(best);
                return true;
            }
        }

        move = Move.NullMove;
        return false;
    }

    private Move Take(int index)
    {
        var move = _moves[index].Move;
        _moves[index] = _moves[_next++];
        return move;
    }
}
