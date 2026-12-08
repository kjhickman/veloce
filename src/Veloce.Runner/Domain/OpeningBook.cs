using System.Globalization;
using System.Text.RegularExpressions;

namespace Veloce.Runner.Domain;

internal abstract partial record OpeningBook
{
    private OpeningBook(string file, string sha256, string extension)
    {
        if (!FileName().IsMatch(file) || !file.EndsWith(extension, StringComparison.Ordinal))
            throw new ArgumentException($"Opening book '{file}' must be a plain '{extension}' file name.", nameof(file));
        if (!DomainSyntax.IsLowerHex(sha256, 64))
            throw new ArgumentException("Expected a lowercase SHA-256 opening book digest.", nameof(sha256));

        File = file;
        Sha256 = sha256;
    }

    public string File { get; }
    public string Sha256 { get; }

    public sealed record Pgn : OpeningBook
    {
        public Pgn(string file, string sha256, int plies) : base(file, sha256, ".pgn")
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(plies, 1);
            Plies = plies;
        }

        public int Plies { get; }
    }

    public sealed record Epd(string File, string Sha256) : OpeningBook(File, Sha256, ".epd");

    public string Token => this switch
    {
        Pgn pgn => string.Create(CultureInfo.InvariantCulture, $"{File}:{pgn.Plies}:{Sha256}"),
        _ => $"{File}:{Sha256}"
    };

    public string Describe() => this switch
    {
        Pgn pgn => string.Create(CultureInfo.InvariantCulture, $"{File} (PGN, {pgn.Plies} plies, sha256 {Sha256})"),
        _ => $"{File} (EPD, sha256 {Sha256})"
    };

    public static OpeningBook ParseToken(string token) => token.Split(':') switch
    {
        [var file, var plies, var sha256] when int.TryParse(plies, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            => new Pgn(file, sha256, count),
        [var file, var sha256] => new Epd(file, sha256),
        _ => throw new ArgumentException($"Invalid opening book token '{token}'.", nameof(token))
    };

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z")]
    private static partial Regex FileName();
}
