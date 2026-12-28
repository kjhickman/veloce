using ChessLite.Uci;

namespace Veloce.Uci.Commands;

internal static class SetOptionCommand
{
    public static void Handle(UciOptions options, UciWriter output, string[] commandParts)
    {
        var nameIndex = commandParts.IndexOfKeyword("name");
        if (nameIndex < 0)
        {
            return;
        }

        var valueIndex = commandParts.IndexOfKeyword("value");
        var nameEnd = valueIndex < 0 ? commandParts.Length : valueIndex;
        var name = string.Join(' ', commandParts[(nameIndex + 1)..nameEnd]);
        var value = valueIndex < 0 ? string.Empty : string.Join(' ', commandParts[(valueIndex + 1)..]);

        if (options.Set(name, value) is { } problem)
        {
            output.Write(new UciMessage.Info { Text = problem });
        }
    }
}
