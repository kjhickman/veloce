using ChessLite.Movement;
using ChessLite.Primitives;
using ChessLite.State;
using Veloce.Engine;

namespace Veloce.Evaluation.Nnue;

internal sealed class AccumulatorStack<TKernel>(Network network, int capacity)
    where TKernel : IKernel
{
    private static readonly HiddenLayer NoRow = default;

    private readonly Accumulator[] _entries = new Accumulator[capacity];

    public ref readonly Accumulator this[int ply] => ref _entries[ply];

    public void Refresh(Position position)
    {
        ref var entry = ref _entries[0];
        entry.White = network.FeatureBias;
        entry.Black = network.FeatureBias;
        var noRows = new FeatureRows(in NoRow, in NoRow);
        for (var pieceType = PieceType.WhitePawn; pieceType <= PieceType.BlackKing; pieceType++)
        {
            var pieces = position.GetPieceBitboard(pieceType);
            while (pieces.IsNotEmpty())
            {
                TKernel.SubAdd(entry, ref entry, noRows, Rows(pieceType, pieces.GetFirstSquare()));
                pieces &= pieces - 1;
            }
        }
    }

    public void Apply(int ply, MoveDelta delta)
    {
        ref readonly var source = ref _entries[ply];
        ref var target = ref _entries[ply + 1];
        var (removed, added) = delta;
        if (delta.IsEmpty)
        {
            target = source;
        }
        else if (removed.Count == 1)
        {
            TKernel.SubAdd(source, ref target, Rows(removed[0]), Rows(added[0]));
        }
        else if (added.Count == 1)
        {
            TKernel.SubSubAdd(source, ref target, Rows(removed[0]), Rows(removed[1]), Rows(added[0]));
        }
        else
        {
            TKernel.SubSubAddAdd(
                source,
                ref target,
                Rows(removed[0]),
                Rows(removed[1]),
                Rows(added[0]),
                Rows(added[1]));
        }
    }

    public int Evaluate(int ply, bool whiteToMove)
    {
        ref readonly var entry = ref _entries[ply];
        ref readonly var us = ref whiteToMove ? ref entry.White : ref entry.Black;
        ref readonly var them = ref whiteToMove ? ref entry.Black : ref entry.White;
        var sum = (long)TKernel.ScreluDot(us, network.UsOutputWeights) + TKernel.ScreluDot(them, network.ThemOutputWeights);
        var scaled = (sum / Network.QA + network.OutputBias) * Network.EvalScale / (Network.QA * Network.QB);
        return (int)Math.Clamp(scaled, -Score.MaxStaticEvaluation, Score.MaxStaticEvaluation);
    }

    private FeatureRows Rows(SquarePiece piece)
    {
        var (square, pieceType) = piece;
        return Rows(pieceType, square);
    }

    private FeatureRows Rows(PieceType pieceType, Square square)
    {
        var index = FeatureTable.Index(pieceType, square);
        var rows = network.FeatureWeights;
        return new FeatureRows(in rows[FeatureTable.White[index]], in rows[FeatureTable.Black[index]]);
    }
}
