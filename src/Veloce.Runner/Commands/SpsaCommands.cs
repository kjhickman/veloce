using System.Collections.Immutable;
using System.Globalization;
using DotMake.CommandLine;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Spsa;

namespace Veloce.Runner.Commands;

[CliCommand(Name = "spsa", Parent = typeof(RootCommand),
    Description = "Tune the engine's Tune_ parameters with SPSA over the tuning build, locally or on one leased remote machine")]
internal sealed class SpsaCommand(SpsaRunner runner, IRemoteProvider remote) : TargetOptions(remote)
{
    public const int DefaultGames = 60_000;
    public const int DefaultBatchPairs = 8;

    [CliOption(Name = "--dirty", Description = "Use tracked and non-ignored worktree files")]
    public bool Dirty { get; set; }

    [CliOption(Name = "--games", Description = "Games to play")]
    public int Games { get; set; } = DefaultGames;

    [CliOption(Name = "--batch-pairs", Description = "Game pairs per batch. Each batch plays one perturbation")]
    public int BatchPairs { get; set; } = DefaultBatchPairs;

    [CliOption(Name = "--learning-rate", Description = "Gain over squared step at the last game. Choose it with the recovery check in docs/spsa.md")]
    public double LearningRate { get; set; } = SpsaGains.DefaultLearningRate;

    [CliOption(Name = "--seed", Required = false, Description = "Seed for perturbation signs, rounding and openings (default: random, recorded in plan.json)")]
    public ulong? Seed { get; set; }

    [CliOption(Name = "--only", Required = false, Description = "Tune only this UCI option, for example Tune_ReverseFutilityMargin (repeatable; default: every Tune_ option)")]
    public string[]? Only { get; set; }

    [CliOption(Name = "--start", Required = false, Description = "Start an option away from its default, as NAME=VALUE (repeatable)")]
    public string[]? Start { get; set; }

    [CliOption(Name = "--concurrency", Description = "Parallel games (0 selects automatically)")]
    public int Concurrency { get; set; }

    [CliOption(Name = "--tc", Description = "Time control in fastchess notation")]
    public string TimeControl { get; set; } = "5+0.05";

    [CliOption(Name = "--hash", Description = "Hash table size in MB")]
    public int Hash { get; set; } = 16;

    [CliOption(Name = "--book", Required = false,
        Description = "Opening book ID or file name pinned in the runner catalog (default: " + OpeningBooks.SprtDefaultId + ")")]
    public string? Book { get; set; }

    public async Task<int> RunAsync(CliContext context) =>
        await runner.RunAsync(BuildRequest(), CommandOutput.Stream(context), context.CancellationToken) == SpsaStop.Failed ? 1 : 0;

    internal SpsaRequest.Start BuildRequest() => new(GetTarget(RemoteWorkload.Spsa), Concurrency, Dirty ? SourcePolicy.Dirty : SourcePolicy.Clean,
        Games, BatchPairs, LearningRate, Seed, [.. Only ?? []], [.. (Start ?? []).Select(ParseStart)],
        Domain.TimeControl.Parse(TimeControl), Hash, OpeningBooks.Find(Book));

    private static KeyValuePair<string, int> ParseStart(string start) =>
        start.Split('=') is [{ Length: > 0 } name, var value]
            && int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            ? new KeyValuePair<string, int>(name, parsed)
            : throw new UsageException($"Invalid --start '{start}'. Use NAME=VALUE, for example Tune_ReverseFutilityMargin=300.");
}

[CliCommand(Name = "resume", Parent = typeof(SpsaCommand), Description = "Continue a stopped SPSA tune from its journal")]
internal sealed class SpsaResumeCommand(SpsaRunner runner, IRemoteProvider remote) : TargetOptions(remote)
{
    [CliArgument(Required = true, Description = "Run ID of the tune, for example 20261218-101500-1a2b3c4d")]
    public string RunId { get; set; } = "";

    [CliOption(Name = "--games", Required = false, Description = "New game cap, to extend the tune (default: the cap it stopped under)")]
    public int? Games { get; set; }

    [CliOption(Name = "--concurrency", Description = "Parallel games (0 selects automatically)")]
    public int Concurrency { get; set; }

    public async Task<int> RunAsync(CliContext context) =>
        await runner.RunAsync(BuildRequest(), CommandOutput.Stream(context), context.CancellationToken) == SpsaStop.Failed ? 1 : 0;

    internal SpsaRequest.Resume BuildRequest() => new(GetTarget(RemoteWorkload.Spsa), Concurrency, Domain.RunId.Parse(RunId), Games);
}
