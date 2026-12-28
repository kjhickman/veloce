using ChessLite;
using ChessLite.Parsing;
using ChessLite.Uci;
using Veloce.Engine;

namespace Veloce.Uci.Commands;

internal static class PositionCommand
{
    public static void Handle(VeloceEngine engine, UciWriter output, string[] commandParts)
    {
        if (commandParts.Length < 2)
        {
            return;
        }

        var index = 1;
        Position position;

        if (commandParts[index].IsKeyword("startpos"))
        {
            position = new Position();
            index++;
        }
        else if (commandParts[index].IsKeyword("fen") && index + 1 < commandParts.Length)
        {
            var fenStart = ++index;

            while (index < commandParts.Length && !commandParts[index].IsKeyword("moves"))
            {
                index++;
            }

            position = Fen.Parse(string.Join(' ', commandParts[fenStart..index]));
        }
        else
        {
            return;
        }

        engine.SetPosition(position);

        if (index >= commandParts.Length || !commandParts[index].IsKeyword("moves"))
        {
            return;
        }

        index++;
        while (index < commandParts.Length)
        {
            var move = commandParts[index++];
            if (!engine.TryMakeUciMove(move.ToLowerInvariant()))
            {
                output.Write(new UciMessage.Info { Text = $"illegal move: {move}" });
                break;
            }
        }
    }
}
