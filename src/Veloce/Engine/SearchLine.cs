using ChessLite.Movement;

namespace Veloce.Engine;

public sealed record SearchLine(Score Score, Move[] PrincipalVariation);
