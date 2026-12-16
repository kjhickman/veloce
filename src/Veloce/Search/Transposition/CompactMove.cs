using ChessLite;
using ChessLite.Movement;
using ChessLite.Primitives;

namespace Veloce.Search.Transposition;

internal readonly struct CompactMove : IEquatable<CompactMove>
{
    private const int CastleFlag = 1 << 15;
    private const int ShortCastleKingFile = 6;

    private readonly ushort _packed;

    public CompactMove(ushort packed)
    {
        _packed = packed;
    }

    public CompactMove(Move move)
    {
        if (move == Move.NullMove)
        {
            _packed = 0;
            return;
        }

        var compact = (int)move.From | ((int)move.To << 6) | ((int)move.PromotedPieceType << 12);
        if (IsCastleMove(move))
        {
            compact |= CastleFlag;
        }

        _packed = (ushort)compact;
    }

    public static implicit operator CompactMove(ushort value) => new(value);

    public static implicit operator ushort(CompactMove value) => value._packed;

    public static bool operator ==(CompactMove left, CompactMove right) => left.Equals(right);

    public static bool operator !=(CompactMove left, CompactMove right) => !(left == right);

    private Square From => (Square)(_packed & 0x3F);

    private Square To => (Square)((_packed >> 6) & 0x3F);

    private PromotedPieceType Promotion => (PromotedPieceType)((_packed >> 12) & 0x7);

    private bool IsCastle => (_packed & CastleFlag) != 0;

    public Move FindMatchingMove(ReadOnlySpan<Move> moveList, int moveCount)
    {
        if (_packed == 0) return Move.NullMove;

        for (var i = 0; i < moveCount; i++)
        {
            var move = moveList[i];
            if (move.From != From || move.To != To || IsCastleMove(move) != IsCastle)
            {
                continue;
            }

            if (Promotion == PromotedPieceType.None || move.PromotedPieceType == Promotion)
            {
                return move;
            }
        }

        return Move.NullMove;
    }

    public Move FindLegalMove(Game game)
    {
        if (_packed == 0)
        {
            return Move.NullMove;
        }

        if (IsCastle)
        {
            return FindLegalCastle(game);
        }

        return game.TryGetLegalMove(From, To, Promotion, out var move) && !IsCastleMove(move) ? move : Move.NullMove;
    }

    private Move FindLegalCastle(Game game)
    {
        var position = game.Position;
        var rook = (position.SideToMove, To.GetFile() == ShortCastleKingFile) switch
        {
            (PlayerColor.White, true) => position.WhiteKingsideRook,
            (PlayerColor.White, false) => position.WhiteQueensideRook,
            (_, true) => position.BlackKingsideRook,
            _ => position.BlackQueensideRook,
        };

        if (rook == Square.None)
        {
            return Move.NullMove;
        }

        Span<char> uci = [FileLetter(From), RankDigit(From), FileLetter(rook), RankDigit(rook)];
        return game.TryParseUciMove(uci, chess960: true, out var castle) ? castle : Move.NullMove;
    }

    private static char FileLetter(Square square) => (char)('a' + square.GetFile());

    private static char RankDigit(Square square) => (char)('1' + square.GetRank());

    private static bool IsCastleMove(Move move) =>
        move.SpecialMoveType is SpecialMoveType.ShortCastle or SpecialMoveType.LongCastle;

    public bool Equals(CompactMove other) => _packed == other._packed;

    public override bool Equals(object? obj) => obj is CompactMove other && Equals(other);

    public override int GetHashCode() => _packed;
}
