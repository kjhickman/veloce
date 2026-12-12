using ChessLite.Movement;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal struct PlyState
{
    public int StaticEval;
    public PieceTo MoveLeadingTo;
    public CompactMove PrimaryKiller;
    public CompactMove SecondaryKiller;

    public static PlyState Empty => new()
    {
        StaticEval = PlyStack.NoStaticEval,
        MoveLeadingTo = PieceTo.None,
    };
}

internal readonly struct PlyStack
{
    public const int NoStaticEval = int.MinValue;

    private const int LookBack = 4;

    private readonly PlyState[] _slots;

    private PlyStack(PlyState[] slots)
    {
        _slots = slots;
    }

    public static PlyStack Create()
    {
        var slots = new PlyState[LookBack + Negamax.PlyCapacity];
        Array.Fill(slots, PlyState.Empty);
        return new PlyStack(slots);
    }

    public ref readonly PlyState this[int ply] => ref _slots[ply + LookBack];

    public void SetStaticEval(int ply, int staticEval) => _slots[ply + LookBack].StaticEval = staticEval;

    public bool IsImproving(int ply, int staticEval)
    {
        var twoPliesUp = this[ply - 2].StaticEval;
        if (twoPliesUp != NoStaticEval)
        {
            return staticEval > twoPliesUp;
        }

        var fourPliesUp = this[ply - 4].StaticEval;
        return fourPliesUp == NoStaticEval || staticEval > fourPliesUp;
    }

    public void SetMoveLeadingTo(int ply, PieceTo move) => _slots[ply + LookBack].MoveLeadingTo = move;

    public (PieceTo Previous, PieceTo BeforePrevious) PreviousMoves(int ply) =>
        (this[ply].MoveLeadingTo, this[ply - 1].MoveLeadingTo);

    public bool IsKiller(int ply, Move move)
    {
        var compactMove = new CompactMove(move);
        ref readonly var state = ref this[ply];
        return compactMove == state.PrimaryKiller || compactMove == state.SecondaryKiller;
    }

    public void StoreKiller(int ply, Move move)
    {
        var compactMove = new CompactMove(move);
        ref var state = ref _slots[ply + LookBack];
        if (compactMove == state.PrimaryKiller)
        {
            return;
        }

        state.SecondaryKiller = state.PrimaryKiller;
        state.PrimaryKiller = compactMove;
    }
}
