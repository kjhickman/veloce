using System.Runtime.InteropServices;
using ChessLite.Movement;
using Veloce.Engine;

namespace Veloce.Search;

internal sealed class RootSearch(RootMoves moves, int depth, SearchLine[] previousLines, Move transpositionMove)
{
    private readonly List<SearchLine> _lines = new(moves.LineCount);

    public IReadOnlyList<SearchLine> Lines => _lines;

    public ProvenMove? ProvenBest { get; private set; }

    public bool IsComplete => _lines.Count == moves.LineCount;

    public Line NextLine()
    {
        var index = _lines.Count;
        var candidates = moves.CandidatesAfter(CollectionsMarshal.AsSpan(_lines));
        var tableMove = index == 0 ? transpositionMove : FirstMoveAmong(previousLines, candidates);
        var previous = index < previousLines.Length ? previousLines[index] : null;
        return new Line(this, candidates, index, depth, tableMove, moves.DiversifiedMove, previous);
    }

    public void Complete(SearchLine line) => _lines.Add(line);

    private void Prove(Move move, int score)
    {
        if (ProvenBest is not { } proven || score > proven.LowerBound)
        {
            ProvenBest = new ProvenMove(move, score);
        }
    }

    private static Move FirstMoveAmong(SearchLine[] lines, ReadOnlySpan<Move> moves)
    {
        foreach (var line in lines)
        {
            if (moves.Contains(line.PrincipalVariation[0]))
            {
                return line.PrincipalVariation[0];
            }
        }

        return Move.NullMove;
    }

    public readonly record struct ProvenMove(Move Move, int LowerBound);

    public readonly ref struct Line(RootSearch search, Span<Move> moves, int index, int depth, Move tableMove, Move diversifiedMove, SearchLine? previous)
    {
        private readonly RootSearch _search = search;

        public Span<Move> Moves { get; } = moves;

        public int Index { get; } = index;

        public int Depth { get; } = depth;

        public Move TableMove { get; } = tableMove;

        public Move DiversifiedMove { get; } = diversifiedMove;

        public SearchLine? Previous { get; } = previous;

        public void Prove(Move move, int score) => _search.Prove(move, score);
    }
}
