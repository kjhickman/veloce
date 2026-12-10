namespace Veloce.Uci.Commands;

internal static class UciTokens
{
    public static bool IsKeyword(this string token, string keyword)
    {
        return token.Equals(keyword, StringComparison.OrdinalIgnoreCase);
    }

    public static int IndexOfKeyword(this string[] tokens, string keyword)
    {
        return Array.FindIndex(tokens, token => token.IsKeyword(keyword));
    }
}
