using System.Text.Json;
using Veloce.Runner.Domain;

namespace Veloce.Runner.UnitTests.Domain;

public class OpponentRosterTests
{
    private const string SourceCommit = "89230a74a966b3400610271eca49c4be241e94cd";

    [Test]
    public async Task ParseAcceptsPinnedReleasesAndUciOptions()
    {
        var roster = OpponentRoster.ParseJson(RosterJson(EngineJson("blunder", "Blunder 8.5.5 64-bit", 2695,
            uncertainty: 20, supportsThreads: true, supportsHash: true, options: """{"Move Overhead":"10"}""")));
        var engine = roster.Engines.Single();

        await Assert.That((roster.SchemaVersion, roster.CcrlList, roster.CcrlSnapshot)).IsEqualTo((1, "40/15", "2024-11-16"));
        await Assert.That((engine.Id, engine.PgnName, engine.Rating, engine.Uncertainty))
            .IsEqualTo(("blunder", "Blunder 8.5.5 64-bit", 2695m, (decimal?)20));
        await Assert.That(engine.ReleaseIdentity).IsEqualTo($"https://example.com/engine@{SourceCommit}");
        await Assert.That((engine.SourceTag, engine.SourceCommit, engine.License)).IsEqualTo(("v1", SourceCommit, "MIT"));
        await Assert.That(engine.SupportsThreads).IsTrue();
        await Assert.That(engine.SupportsHash).IsTrue();
        await Assert.That(engine.UciOptions["Move Overhead"]).IsEqualTo("10");
        await Assert.That(engine.UciOptions.ContainsKey("Hash")).IsFalse();
    }

    [Test]
    public async Task HashSupportDefaultsToOffAndHashIsNotAUciOption()
    {
        var roster = OpponentRoster.ParseJson(RosterJson(EngineJson("pulse", "Pulse 1.7.1 64-bit", 1510)));

        await Assert.That(roster.Engines.Single().SupportsHash).IsFalse();
        await Assert.That(() => OpponentRoster.ParseJson(RosterJson(EngineJson("pulse", "Pulse 1.7.1 64-bit", 1510,
            options: """{"Hash":"16"}"""))))
            .Throws<UsageException>();
    }

    [Test]
    [Arguments("blunder", "Other")]
    [Arguments("other", "Blunder")]
    [Arguments("other", "Veloce")]
    public async Task ParseRejectsDuplicateIdsAndNamesOrCandidateCollision(string id, string name)
    {
        var json = RosterJson(EngineJson("blunder", "Blunder", 2695), EngineJson(id, name, 2400));

        await Assert.That(() => OpponentRoster.ParseJson(json)).Throws<UsageException>();
    }

    [Test]
    [Arguments("\"schemaVersion\": 1", "\"schemaVersion\": 2")]
    [Arguments("\"id\": \"blunder\"", "\"id\": \"Blunder\"")]
    [Arguments("\"id\": \"blunder\"", "\"id\": \"../blunder\"")]
    [Arguments("\"pgnName\": \"Blunder\"", "\"pgnName\": \"\"")]
    [Arguments("\"elo\": 2695", "\"elo\": 0")]
    [Arguments("\"elo\": 2695", "\"elo\": 1e500")]
    [Arguments("\"elo\": 2695", "\"elo\": \"NaN\"")]
    [Arguments("\"uncertainty\": null", "\"uncertainty\": 0")]
    [Arguments("\"uncertainty\": null", "\"uncertainty\": -2")]
    [Arguments(SourceCommit, "main")]
    [Arguments(SourceCommit, "89230A74A966B3400610271ECA49C4BE241E94CD")]
    [Arguments("\"uciOptions\": {}", "\"uciOptions\": {\"Hash\":\"\"}")]
    [Arguments("\"uciOptions\": {}", "\"uciOptions\": {\"\":\"16\"}")]
    [Arguments("\"uciOptions\": {}", "\"uciOptions\": {\"Hash\":16}")]
    [Arguments("\"uciOptions\": {}", "\"uciOptions\": {\"Hash=1\":\"16\"}")]
    [Arguments("\"uciOptions\": {}", "\"uciOptions\": {\"Hash\":\"16\\n32\"}")]
    public async Task ParseRejectsInvalidRosterData(string original, string replacement)
    {
        var json = RosterJson(EngineJson("blunder", "Blunder", 2695)).Replace(original, replacement, StringComparison.Ordinal);

        await Assert.That(() => OpponentRoster.ParseJson(json)).Throws<UsageException>();
    }

    [Test]
    public async Task SelectUsesAnInclusiveEloBandForEnabledEngines()
    {
        var roster = SelectionRoster();
        var selected = roster.Select(new RosterSelection(minElo: 2300, maxElo: 2600, anchorMode: AnchorMode.Fixed), 1);

        await Assert.That(string.Join(',', selected.Engines.Select(engine => engine.Id))).IsEqualTo("minimal,blunder");
    }

    [Test]
    public async Task ExplicitFiltersUseExactIdOrPgnNameAndKeepRosterOrder()
    {
        var roster = SelectionRoster();
        var selected = roster.Select(new RosterSelection(engineFilters: ["blunder", "Minimal 0.6", "minimal"], minElo: 3000, anchorMode: AnchorMode.Fixed), 1);

        await Assert.That(string.Join(',', selected.Engines.Select(engine => engine.Id))).IsEqualTo("minimal,blunder");
    }

    [Test]
    public async Task SelectRejectsUnmatchedFiltersAndEmptySelections()
    {
        var roster = SelectionRoster();

        await Assert.That(() => roster.Select(new RosterSelection(engineFilters: ["BlUnDeR"]), 1)).Throws<UsageException>();
        await Assert.That(() => roster.Select(new RosterSelection(minElo: 2700), 1)).Throws<UsageException>();
    }

    [Test]
    public async Task LooseAnchorsRequireUncertaintyForEverySelectedOpponent()
    {
        var roster = SelectionRoster();
        var looseBlunder = new RosterSelection(engineFilters: ["blunder"], anchorMode: AnchorMode.Loose);

        await Assert.That(roster.Select(looseBlunder, 1).Engines.Single().Uncertainty).IsEqualTo(24m);
        await Assert.That(() => roster.Select(new RosterSelection(anchorMode: AnchorMode.Loose), 1)).Throws<UsageException>();
    }

    [Test]
    public async Task MultithreadedMatchesRequireSupportOnlyFromSelectedOpponents()
    {
        var roster = SelectionRoster();

        await Assert.That(roster.Select(new RosterSelection(engineFilters: ["blunder"]), 4).Engines.Single().Id).IsEqualTo("blunder");
        await Assert.That(() => roster.Select(new RosterSelection(), 4)).Throws<UsageException>();
    }

    private static OpponentRoster SelectionRoster() => OpponentRoster.ParseJson(RosterJson(
        EngineJson("pulse", "Pulse 1.6", 1500), EngineJson("minimal", "Minimal 0.6", 2300),
        EngineJson("blunder", "Blunder 8.5.5", 2600, 24, supportsThreads: true),
        EngineJson("disabled", "Disabled 1.0", 2500, enabled: false)));

    internal static string RosterJson(params string[] engines) => $$"""
        {
          "schemaVersion": 1,
          "ccrl": { "list": "40/15", "snapshot": "2024-11-16" },
          "engines": [{{string.Join(',', engines)}}]
        }
        """;

    internal static string EngineJson(string id, string name, int elo, int? uncertainty = null,
        bool supportsThreads = false, bool enabled = true, string options = "{}", bool supportsHash = false) => $$"""
        {
          "id": {{JsonSerializer.Serialize(id)}},
          "pgnName": {{JsonSerializer.Serialize(name)}},
          "elo": {{JsonSerializer.Serialize(elo)}},
          "uncertainty": {{JsonSerializer.Serialize(uncertainty)}},
          "supportsThreads": {{JsonSerializer.Serialize(supportsThreads)}},
          "supportsHash": {{JsonSerializer.Serialize(supportsHash)}},
          "enabled": {{JsonSerializer.Serialize(enabled)}},
          "uciOptions": {{options}},
          "source": {
            "repo": "https://example.com/engine",
            "tag": "v1",
            "commit": "{{SourceCommit}}",
            "license": "MIT"
          }
        }
        """;
}
