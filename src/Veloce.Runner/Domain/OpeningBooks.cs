using System.Collections.Immutable;

namespace Veloce.Runner.Domain;

internal sealed record BookDownload(Uri ZipUrl, string ZipSha256);

internal sealed record PinnedBook(string Id, OpeningBook Book, BookDownload? Download);

internal static class OpeningBooks
{
    public const string SprtDefaultId = "8moves";

    public static PinnedBook EightMoves { get; } = new("8moves",
        new OpeningBook.Pgn("8moves_v3.pgn", "04fcce1488a94f3b7795cef6f74d89016eb278328897c1018e6162c5967273f5", 16),
        Download: null);

    public static PinnedBook UhoLichess { get; } = new("uho",
        new OpeningBook.Epd("UHO_Lichess_4852_v1.epd", "7a7f6470615a69c6cf23d565417701d38732876f480af90d67b42abade35644a"),
        new BookDownload(
            new Uri("https://raw.githubusercontent.com/official-stockfish/books/426eca422c202ef381a1380ada1873a7f185c4b9/UHO_Lichess_4852_v1.epd.zip"),
            "4e298f11e8acfa106babe02968f2e61582145e7874c59284690b20b9650e0e07"));

    public static ImmutableArray<PinnedBook> All { get; } = [EightMoves, UhoLichess];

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
