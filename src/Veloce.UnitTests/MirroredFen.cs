namespace Veloce.UnitTests;

internal static class MirroredFen
{
    public static string Of(string fen)
    {
        var fields = fen.Split(' ');
        fields[0] = SwapCase(string.Join('/', fields[0].Split('/').Reverse()));
        fields[1] = fields[1] == "w" ? "b" : "w";
        fields[2] = SwapCase(fields[2]);
        if (fields[3] != "-")
        {
            fields[3] = $"{fields[3][0]}{(fields[3][1] == '3' ? '6' : '3')}";
        }

        return string.Join(' ', fields);
    }

    private static string SwapCase(string text) =>
        new(text.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)).ToArray());
}
