using System.Collections.Immutable;

namespace Veloce.Runner.Domain;

internal sealed record PinnedBook(string Id, OpeningBook Book);

internal static class OpeningBooks
{
    public const string SprtDefaultId = "8moves";

    public static PinnedBook EightMoves { get; } = new("8moves",
        new OpeningBook.Pgn("8moves_v3.pgn", "04fcce1488a94f3b7795cef6f74d89016eb278328897c1018e6162c5967273f5", 16));

    public static ImmutableArray<PinnedBook> All { get; } = [EightMoves];

    public static OpeningBook Sprt => Find(SprtDefaultId);

    public static OpeningBook Gauntlet => EightMoves.Book;

    public static OpeningBook Find(string? name)
    {
        if (name is null)
            return Sprt;

        return All.FirstOrDefault(pinned => Names(pinned).Contains(name, StringComparer.OrdinalIgnoreCase))?.Book
            ?? throw new UsageException($"Unknown opening book '{name}'. Known books: {string.Join(", ", All.Select(pinned => $"{pinned.Id} ({pinned.Book.File})"))}.");
    }

    private static string[] Names(PinnedBook pinned) =>
        [pinned.Id, pinned.Book.File, Path.GetFileNameWithoutExtension(pinned.Book.File)];
}
