using Veloce.Runner.Domain;
using static Veloce.Runner.UnitTests.Domain.OpponentRosterTests;

namespace Veloce.Runner.UnitTests.Domain;

public class OrdoTests
{
    [Test]
    [Arguments(false, "-m")]
    [Arguments(true, "-y")]
    public async Task ArgumentsUseOneAnchorModeWithoutAverageAnchors(bool loose, string anchorFlag)
    {
        var files = new EvidenceFiles(Path.Combine("some root", "result"));
        var args = Ordo.BuildArguments(loose ? AnchorMode.Loose : AnchorMode.Fixed, files, 875, 4);
        string[] expected = ["-q", "-G", "-M", "-p", Path.Combine(files.Root, "games.pgn"), anchorFlag,
            Path.Combine(files.Root, "anchors.csv"), "-W", "-D", "-s", "875", "-F", "95", "-n", "4", "-o",
            Path.Combine(files.Root, "ratings.txt"), "-c", Path.Combine(files.Root, "ratings.csv")];

        await Assert.That(args.SequenceEqual(expected)).IsTrue();
        await Assert.That(args.Any(arg => arg is "-a" or "-A")).IsFalse();
    }

    [Test]
    public async Task AnchorsCsvEscapesExactPgnNamesAndAddsUncertaintyOnlyInLooseMode()
    {
        var roster = OpponentRoster.ParseJson(RosterJson(EngineJson("minimal", "Minimal \"Test\", 64-bit", 2416, 22)));

        await Assert.That(Ordo.FormatAnchorsCsv(roster, AnchorMode.Fixed)).IsEqualTo("\"Minimal \"\"Test\"\", 64-bit\",2416\r\n");
        await Assert.That(Ordo.FormatAnchorsCsv(roster, AnchorMode.Loose)).IsEqualTo("\"Minimal \"\"Test\"\", 64-bit\",2416,22\r\n");
    }

    [Test]
    public async Task LooseAnchorCsvRejectsMissingUncertaintyInsteadOfMixingModes()
    {
        var roster = OpponentRoster.ParseJson(RosterJson(EngineJson("minimal", "Minimal 64-bit", 2416)));

        await Assert.That(() => Ordo.FormatAnchorsCsv(roster, AnchorMode.Loose)).Throws<UsageException>();
    }

    [Test]
    public async Task RatingsUseNamedColumnsAndPreserveQuotedPlayerNames()
    {
        using var csv = new StringReader("""
            "PLAYED","ERROR","PLAYER","#","RATING"
            12,"-","Minimal ""Chess"", 64-bit",2,2416.25
            20,12.5,"Veloce",1,2505.75
            """);
        var report = Ordo.ParseRatingsCsv(csv);

        await Assert.That(report.Rows.Length).IsEqualTo(2);
        await Assert.That(report.Rows[0]).IsEqualTo(new EngineRating("Minimal \"Chess\", 64-bit", 2416.25m, null, 12));
        await Assert.That(report.Veloce).IsEqualTo(new EngineRating("Veloce", 2505.75m, 12.5m, 20));
    }

    [Test]
    [Arguments("")]
    [Arguments("PLAYER,RATING,ERROR,PLAYED\nMinimal,2400,-,4")]
    [Arguments("PLAYER,RATING,ERROR,PLAYED\nVeloce,2400,-,4\nVeloce,2440,2,2")]
    [Arguments("PLAYER,RATING,ERROR,PLAYED\nVeloce,2400,-,0")]
    [Arguments("PLAYER,RATING,ERROR,PLAYED\nVeloce,2400,-,-1")]
    [Arguments("PLAYER,RATING,ERROR,PLAYED\nVeloce,NaN,-,1")]
    [Arguments("PLAYER,RATING,ERROR,PLAYED\nVeloce,2400,-1,1")]
    [Arguments("PLAYER,RATING,RATING,PLAYED\nVeloce,2400,-,1")]
    [Arguments("PLAYER,RATING,ERROR\nVeloce,2400,-")]
    [Arguments("PLAYER,RATING,ERROR,PLAYED\n\"Veloce,2400,-,1")]
    [Arguments("PLAYER,RATING,ERROR,PLAYED\nVeloce,2400,-,4,EXTRA")]
    public async Task RatingsRejectMissingOrMalformedEvidence(string data)
    {
        using var csv = new StringReader(data);

        await Assert.That(() => Ordo.ParseRatingsCsv(csv)).Throws<RunnerException>();
    }
}
