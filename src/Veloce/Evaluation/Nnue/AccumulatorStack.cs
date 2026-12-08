using ChessLite.Movement;
using ChessLite.Primitives;
using ChessLite.State;
using Veloce.Engine;

namespace Veloce.Evaluation.Nnue;

internal sealed class AccumulatorStack<TKernel>(Network network, int capacity)
    where TKernel : IKernel
{
    private static readonly HiddenLayer NoRow;

    private readonly Accumulator[] _entries = new Accumulator[capacity];

    public ref readonly Accumulator this[int ply] => ref _entries[ply];

    public void Refresh(Position position)
    {
        ref var entry = ref _entries[0];
        entry.White = network.FeatureBias;
        entry.Black = network.FeatureBias;
        var rows = network.FeatureWeights;
        for (var pieceType = PieceType.WhitePawn; pieceType <= PieceType.BlackKing; pieceType++)
        {
            var pieces = position.GetPieceBitboard(pieceType);
            while (pieces.IsNotEmpty())
            {
                var index = FeatureTable.Index(pieceType, pieces.GetFirstSquare());
                TKernel.Update(entry.White, ref entry.White, NoRow, NoRow, rows[FeatureTable.White[index]], NoRow);
                TKernel.Update(entry.Black, ref entry.Black, NoRow, NoRow, rows[FeatureTable.Black[index]], NoRow);
                pieces &= pieces - 1;
            }
        }
    }

    public void Apply(int ply, MoveDelta delta)
    {
        ref readonly var source = ref _entries[ply];
        ref var target = ref _entries[ply + 1];
        var (removed, added) = delta;
        Update(source.White, ref target.White, FeatureTable.White, removed, added);
        Update(source.Black, ref target.Black, FeatureTable.Black, removed, added);
    }

    public int Evaluate(int ply, bool whiteToMove)
    {
        ref readonly var entry = ref _entries[ply];
        ref readonly var us = ref whiteToMove ? ref entry.White : ref entry.Black;
        ref readonly var them = ref whiteToMove ? ref entry.Black : ref entry.White;
        var sum = TKernel.ScreluDot(us, network.UsOutputWeights) + TKernel.ScreluDot(them, network.ThemOutputWeights);
        var scaled = ((long)(sum / Network.QA) + network.OutputBias) * Network.EvalScale / (Network.QA * Network.QB);
        return (int)Math.Clamp(scaled, -Score.MaxStaticEvaluation, Score.MaxStaticEvaluation);
    }

    private void Update(
        in HiddenLayer source,
        ref HiddenLayer target,
        ReadOnlySpan<int> features,
        SquarePieceList removed,
        SquarePieceList added) =>
        TKernel.Update(
            source,
            ref target,
            Row(features, removed, 0),
            Row(features, removed, 1),
            Row(features, added, 0),
            Row(features, added, 1));

    private ref readonly HiddenLayer Row(ReadOnlySpan<int> features, SquarePieceList pieces, int index)
    {
        if (index >= pieces.Count)
        {
            return ref NoRow;
        }

        var (square, pieceType) = pieces[index];
        return ref network.FeatureWeights[features[FeatureTable.Index(pieceType, square)]];
    }
}
