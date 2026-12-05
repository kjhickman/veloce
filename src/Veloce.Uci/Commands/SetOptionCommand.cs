namespace Veloce.Uci.Commands;

internal static class SetOptionCommand
{
    public static void Handle(UciOptions options, string[] commandParts)
    {
        var nameIndex = FindTokenIndex(commandParts, "name");
        if (nameIndex < 0)
        {
            return;
        }

        var valueIndex = FindTokenIndex(commandParts, "value");
        var nameEnd = valueIndex < 0 ? commandParts.Length : valueIndex;
        var name = string.Join(' ', commandParts[(nameIndex + 1)..nameEnd]);
        var value = valueIndex < 0 ? string.Empty : string.Join(' ', commandParts[(valueIndex + 1)..]);

        options.Set(name, value);
    }

    private static int FindTokenIndex(string[] commandParts, string token)
    {
        return Array.FindIndex(commandParts, part => part.Equals(token, StringComparison.OrdinalIgnoreCase));
    }
}
