using ChessLite;

namespace Veloce.Engine;

public sealed record SearchLine(Score Score, Move[] PrincipalVariation);
