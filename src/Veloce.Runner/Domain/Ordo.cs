using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace Veloce.Runner.Domain;

internal static class Ordo
{
    private const NumberStyles RatingStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint
        | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    public static string FormatAnchorsCsv(OpponentRoster selectedOpponents, AnchorMode mode)
    {
        selectedOpponents.ValidateMatch(1, mode);
        var csv = new StringBuilder();
        foreach (var engine in selectedOpponents.Engines)
        {
            csv.Append('"').Append(engine.PgnName.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
            csv.Append(CultureInfo.InvariantCulture, $",{engine.Rating}");
            if (mode == AnchorMode.Loose)
                csv.Append(CultureInfo.InvariantCulture, $",{engine.Uncertainty}");

            csv.Append("\r\n");
        }

        return csv.ToString();
    }

    public static string[] BuildArguments(AnchorMode mode, EvidenceFiles files, int simulations, int cpus)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(simulations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(cpus, 1);

        var anchorFlag = mode switch
        {
            AnchorMode.Fixed => "-m",
            AnchorMode.Loose => "-y",
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        return ["-q", "-G", "-M", "-p", files.Pgn, anchorFlag, files.Anchors, "-W", "-D", "-s",
            simulations.ToString(CultureInfo.InvariantCulture), "-F", "95", "-n",
            cpus.ToString(CultureInfo.InvariantCulture), "-o", files.RatingsText, "-c", files.RatingsCsv];
    }

    public static OrdoReport ParseRatingsCsv(TextReader reader, string candidateName = OpponentRoster.CandidateName)
    {
        using var csv = new TextFieldParser(reader) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        csv.SetDelimiters(",");
        try
        {
            var header = csv.ReadFields() ?? throw new RunnerException("Ordo ratings CSV is empty.");
            var playerColumn = FindColumn(header, "PLAYER");
            var ratingColumn = FindColumn(header, "RATING");
            var errorColumn = FindColumn(header, "ERROR");
            var playedColumn = FindColumn(header, "PLAYED");
            var rows = ImmutableArray.CreateBuilder<EngineRating>();
            EngineRating? candidate = null;

            while (csv.ReadFields() is { } fields)
            {
                if (fields.Length != header.Length || string.IsNullOrWhiteSpace(fields[playerColumn])
                    || !decimal.TryParse(fields[ratingColumn], RatingStyle, CultureInfo.InvariantCulture, out var elo)
                    || !int.TryParse(fields[playedColumn], NumberStyles.Integer, CultureInfo.InvariantCulture, out var played)
                    || played <= 0)
                    throw new RunnerException($"Invalid Ordo ratings CSV row {rows.Count + 2}.");

                decimal? error = null;
                var errorText = fields[errorColumn].Trim();
                if (errorText != "-")
                {
                    if (!decimal.TryParse(errorText, RatingStyle, CultureInfo.InvariantCulture, out var value) || value < 0)
                        throw new RunnerException($"Invalid Ordo ratings CSV error in row {rows.Count + 2}.");

                    error = value;
                }

                var row = new EngineRating(fields[playerColumn], elo, error, played);
                rows.Add(row);
                if (row.Player == candidateName)
                {
                    if (candidate is not null)
                        throw new RunnerException($"Ordo ratings CSV contains more than one '{candidateName}' row.");

                    candidate = row;
                }
            }

            return new OrdoReport(rows.ToImmutable(), candidate
                ?? throw new RunnerException($"Ordo ratings CSV contains no '{candidateName}' row."));
        }
        catch (MalformedLineException ex)
        {
            throw new RunnerException($"Malformed Ordo ratings CSV at line {ex.LineNumber}.", ex);
        }
    }

    public static async Task<EngineRating> ReadVeloceRatingAsync(EvidenceFiles files, CancellationToken ct)
    {
        try
        {
            using var reader = new StringReader(await File.ReadAllTextAsync(files.RatingsCsv, ct));
            return ParseRatingsCsv(reader).Veloce;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RunnerException($"Cannot read Ordo ratings '{files.RatingsCsv}': {ex.Message}", ex);
        }
    }

    private static int FindColumn(string[] header, string name)
    {
        var index = Array.IndexOf(header, name);
        if (index < 0 || index != Array.LastIndexOf(header, name))
            throw new RunnerException($"Ordo ratings CSV requires one {name} column.");

        return index;
    }
}
