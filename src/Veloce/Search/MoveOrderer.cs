using ChessLite.Movement;
using ChessLite.Primitives;
using Veloce.Search.Transposition;

namespace Veloce.Search;

internal sealed class MoveOrderer
{
    private const int TranspositionMoveScore = 1_000_000;
    private const int CaptureOrderingBaseScore = 100_000;
    private const int CaptureOrderingVictimMultiplier = 16;
    private const int PrimaryKillerMoveScore = 90_000;
    private const int SecondaryKillerMoveScore = 80_000;
    private const int MaxHistoryMoveScore = 70_000;
    private const int PawnOrderingValue = 100;
    private const int KnightOrderingValue = 320;
    private const int BishopOrderingValue = 330;
    private const int RookOrderingValue = 500;
    private const int QueenOrderingValue = 900;
    private const int KingOrderingValue = 20_000;

    private readonly CompactMove[] _primaryKillers = new CompactMove[Negamax.MaxSearchPly];
    private readonly CompactMove[] _secondaryKillers = new CompactMove[Negamax.MaxSearchPly];
    private readonly int[,,] _history = new int[2, 64, 64];

    public Move PickNextRootMove(Span<Move> moves, int moveCount, int startIndex, Move tableMove, Move diversifiedRootMove)
    {
        if (startIndex == 0 && diversifiedRootMove != Move.NullMove)
        {
            for (var i = 0; i < moveCount; i++)
            {
                if (moves[i] == diversifiedRootMove)
                {
                    (moves[startIndex], moves[i]) = (moves[i], moves[startIndex]);
                    return moves[startIndex];
                }
            }
        }

        return PickNextMove(moves, moveCount, startIndex, tableMove, 0, useKillers: false);
    }

    public Move PickNextMove(Span<Move> moves, int moveCount, int startIndex, Move tableMove, int ply, bool useKillers)
    {
        var bestIndex = startIndex;
        var bestScore = ScoreMove(moves[startIndex], tableMove, ply, useKillers);

        for (var i = startIndex + 1; i < moveCount; i++)
        {
            var score = ScoreMove(moves[i], tableMove, ply, useKillers);
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }

        (moves[startIndex], moves[bestIndex]) = (moves[bestIndex], moves[startIndex]);
        return moves[startIndex];
    }

    private int ScoreMove(Move move, Move tableMove, int ply, bool useKillers)
    {
        if (move == tableMove)
        {
            return TranspositionMoveScore;
        }

        if (move.IsCapture)
        {
            var victimValue = GetPieceValue(move.CapturedPieceType);
            var attackerValue = GetPieceValue(move.PieceType);
            return CaptureOrderingBaseScore + (victimValue * CaptureOrderingVictimMultiplier) - attackerValue;
        }

        if (!useKillers || ply >= Negamax.MaxSearchPly)
        {
            return 0;
        }

        var compactMove = new CompactMove(move);
        if (compactMove == _primaryKillers[ply])
        {
            return PrimaryKillerMoveScore;
        }

        if (compactMove == _secondaryKillers[ply])
        {
            return SecondaryKillerMoveScore;
        }

        return _history[GetSideIndex(move.PieceType), (int)move.From, (int)move.To];
    }

    public bool IsKillerMove(int ply, Move move)
    {
        if (ply >= Negamax.MaxSearchPly)
        {
            return false;
        }

        var compactMove = new CompactMove(move);
        return compactMove == _primaryKillers[ply] || compactMove == _secondaryKillers[ply];
    }

    public void RecordQuietCutoff(int ply, Move move, int depth)
    {
        StoreKiller(ply, move);
        StoreHistory(move, depth);
    }

    private void StoreKiller(int ply, Move move)
    {
        if (ply >= Negamax.MaxSearchPly)
        {
            return;
        }

        var compactMove = new CompactMove(move);
        if (compactMove == _primaryKillers[ply])
        {
            return;
        }

        _secondaryKillers[ply] = _primaryKillers[ply];
        _primaryKillers[ply] = compactMove;
    }

    private void StoreHistory(Move move, int depth)
    {
        var side = GetSideIndex(move.PieceType);
        var from = (int)move.From;
        var to = (int)move.To;
        var bonus = depth * depth;
        _history[side, from, to] = Math.Min(MaxHistoryMoveScore, _history[side, from, to] + bonus);
    }

    private static int GetSideIndex(PieceType pieceType)
    {
        return pieceType switch
        {
            PieceType.WhitePawn or PieceType.WhiteKnight or PieceType.WhiteBishop or PieceType.WhiteRook or PieceType.WhiteQueen or PieceType.WhiteKing => 0,
            _ => 1,
        };
    }

    private static int GetPieceValue(PieceType pieceType)
    {
        return pieceType switch
        {
            PieceType.WhitePawn or PieceType.BlackPawn => PawnOrderingValue,
            PieceType.WhiteKnight or PieceType.BlackKnight => KnightOrderingValue,
            PieceType.WhiteBishop or PieceType.BlackBishop => BishopOrderingValue,
            PieceType.WhiteRook or PieceType.BlackRook => RookOrderingValue,
            PieceType.WhiteQueen or PieceType.BlackQueen => QueenOrderingValue,
            PieceType.WhiteKing or PieceType.BlackKing => KingOrderingValue,
            _ => 0,
        };
    }
}
