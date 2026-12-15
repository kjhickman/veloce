using System.Collections.Immutable;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;

namespace Veloce.Runner.Remote;

internal sealed class RemoteJobProtocol(TournamentWorker worker, string workRoot = RemoteLayout.WorkRoot, string imageRoot = RemoteLayout.ImageRoot,
    string fastchessPath = RemoteLayout.Fastchess, string ordoPath = RemoteLayout.Ordo, string runnerPath = RemoteLayout.Worker)
    : IRemoteWorkerProtocol
{
    private const int ProtocolVersion = 3;
    private const UnixFileMode FileModeBits = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode ExecutableModeBits = FileModeBits | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static async Task<JobBundle> PackAsync(PreparedJob job, CancellationToken ct)
    {
        var scratch = Directory.CreateTempSubdirectory("veloce-job-");
        try
        {
            return new JobBundle(job.Id, await PackAsync(job, scratch.FullName, ct), scratch);
        }
        catch
        {
            scratch.Delete(recursive: true);
            throw;
        }
    }

    public static async Task<string> PackEnginesAsync(string engineDirectory, bool withBaseline, string archivePath, CancellationToken ct)
    {
        await using var bundle = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write);
        await using var zip = new GZipStream(bundle, CompressionLevel.Fastest);
        await using var tar = new TarWriter(zip);
        await WriteEnginesAsync(tar, engineDirectory, withBaseline, "", ct);
        return archivePath;
    }

    private static async Task<string> PackAsync(PreparedJob job, string scratchDirectory, CancellationToken ct)
    {
        var wire = WireJob.FromJob(job);
        var path = Path.Combine(scratchDirectory, $"{job.Id}.bundle.tar.gz");
        await using var bundle = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await using var zip = new GZipStream(bundle, CompressionLevel.Fastest);
        await using var tar = new TarWriter(zip);
        using var json = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(wire, JsonOptions));
        await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "job.json") { DataStream = json, Mode = FileModeBits }, ct);
        await WriteEnginesAsync(tar, job.EngineDirectory, job.Match is MatchPlan.HeadToHead, "engines", ct);
        return path;
    }

    private static async Task WriteEnginesAsync(TarWriter tar, string engineDirectory, bool withBaseline, string prefix, CancellationToken ct)
    {
        var engines = new DirectoryInfo(engineDirectory);
        RequireNotLink(engines);
        await AddEngineAsync("candidate");
        if (withBaseline)
            await AddEngineAsync("baseline");

        async Task AddEngineAsync(string kind)
        {
            var directory = new DirectoryInfo(Path.Combine(engines.FullName, kind));
            RequireNotLink(directory);
            if (!File.Exists(Path.Combine(directory.FullName, "Veloce.Uci")))
                throw new RunnerException($"Published {kind} executable was not found in '{directory.FullName}'.");

            await AddDirectoryAsync(directory, prefix.Length == 0 ? kind : $"{prefix}/{kind}");
        }

        async Task AddDirectoryAsync(DirectoryInfo directory, string root)
        {
            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                RequireNotLink(item);
                if (item.Name is "." or ".." || item.Name.AsSpan().ContainsAny('/', '\\', ':'))
                    throw new RunnerException($"Unsafe bundle entry name '{item.Name}'.");

                var name = $"{root}/{item.Name}";
                if (item is DirectoryInfo child)
                {
                    await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, name) { Mode = ExecutableModeBits }, ct);
                    await AddDirectoryAsync(child, name);
                }
                else
                {
                    await using var stream = File.OpenRead(item.FullName);
                    var mode = item.Name == "Veloce.Uci" ? ExecutableModeBits : FileModeBits;
                    await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = stream, Mode = mode }, ct);
                }
            }
        }
    }

    public async Task<int> ExecuteAsync(RunId id, Action<RunLine> onLine, CancellationToken ct)
    {
        var jobRoot = Path.Combine(workRoot, id.Value);
        var path = Path.Combine(jobRoot, "job.json");
        var opponentsDirectory = Path.Combine(imageRoot, "engines");
        MatchPlan plan;
        try
        {
            await using var stream = File.OpenRead(path);
            using var document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowDuplicateProperties = false }, ct);
            var root = document.RootElement;
            var protocolVersion = ReadVersion(root, "protocolVersion");
            var rulesVersion = ReadVersion(root, "rulesVersion");
            if (protocolVersion is not (null or ProtocolVersion) || rulesVersion is not (null or MatchPlan.RulesVersion))
                throw new RunnerException($"Incompatible remote job protocol/rules version {protocolVersion}/{rulesVersion}. Rebuild the runner image with `just remote build-image`.");

            var job = root.Deserialize<WireJob>(JsonOptions) ?? throw new RunnerException("Remote job is empty.");
            if (job.RunId != id.Value)
                throw new RunnerException($"Remote job run ID '{job.RunId}' does not match '{id}'.");

            var schedule = new MatchSchedule(TimeControl.Parse(job.Schedule.TimeControl), job.Schedule.Rounds,
                job.Schedule.EngineThreads, job.Schedule.Concurrency, job.Schedule.HashMegabytes);
            var book = OpeningBook.ParseToken(job.Book);
            plan = job switch
            {
                { Kind: "headToHead", Gauntlet: null } => new MatchPlan.HeadToHead(schedule, book,
                    job.Sprt is { } sprt ? SprtBounds.Create(sprt.Mode, sprt.Elo0, sprt.Elo1) : null, job.Ponder),
                { Kind: "gauntlet", Sprt: null, Ponder: false, Gauntlet: { } gauntlet } => new MatchPlan.Gauntlet(schedule, book,
                    await ResolveOpponentsAsync(gauntlet.Opponents, opponentsDirectory, ct), gauntlet.AnchorMode, gauntlet.Simulations),
                _ => throw new RunnerException("Remote job must contain exactly one matching head-to-head or gauntlet plan.")
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or UsageException)
        {
            throw new RunnerException($"Invalid remote job '{path}': {ex.Message}", ex);
        }

        var prepared = new PreparedJob(id, plan, Path.Combine(jobRoot, "engines"));
        var host = new WorkerEnvironment(fastchessPath, runnerPath, ordoPath, RemoteLayout.BookPath(imageRoot, plan.Book), opponentsDirectory,
            RemoteLayout.EngineRid, Environment.ProcessorCount);
        var evidence = await worker.ExecuteAsync(prepared, host, new EvidenceFiles(jobRoot), onLine, ct);
        return evidence.Receipt.Stop switch
        {
            WorkerStop.Finished => 0,
            WorkerStop.Canceled => 130,
            _ => evidence.Receipt.Stages.FirstOrDefault(stage => !MatchValidation.Succeeded(stage.Exit))?.Exit.Code ?? 1
        };
    }

    private async Task<OpponentRoster> ResolveOpponentsAsync(WireOpponent[] requested, string directory, CancellationToken ct)
    {
        var manifest = await OpponentRoster.LoadAsync(Path.Combine(imageRoot, "engines.json"), ct);
        var packaged = manifest.Engines.ToDictionary(opponent => opponent.Id, StringComparer.Ordinal);
        var selected = ImmutableArray.CreateBuilder<RatedOpponent>(requested.Length);
        foreach (var opponent in requested)
        {
            if (opponent is null || opponent.Id is null || !packaged.Remove(opponent.Id, out var engine)
                || opponent.PgnName != engine.PgnName || opponent.ReleaseIdentity != engine.ReleaseIdentity)
                throw new RunnerException($"Remote opponent '{opponent?.Id}' does not match a unique packaged ID, PGN name and release identity. Rebuild the runner image with `just remote build-image` if the roster changed.");

            var executable = TournamentWorker.OpponentExecutable(directory, engine.Id, RemoteLayout.EngineRid);
            if (!File.Exists(executable))
                throw new RunnerException($"Packaged opponent '{engine.Id}' is missing '{executable}'. Rebuild the runner image with `just remote build-image`.");
            if (opponent.Rating <= 0 || opponent.Uncertainty is <= 0 || opponent.UciOptions.Any(option =>
                !OpponentRoster.IsText(option.Key) || option.Key.Contains('=') || !OpponentRoster.IsText(option.Value)))
                throw new RunnerException($"Remote opponent '{engine.Id}' has invalid rating, uncertainty or UCI options.");

            selected.Add(engine with
            {
                Rating = opponent.Rating,
                Uncertainty = opponent.Uncertainty,
                SupportsThreads = opponent.SupportsThreads,
                SupportsHash = opponent.SupportsHash,
                UciOptions = opponent.UciOptions.WithComparers(StringComparer.Ordinal)
            });
        }

        return new OpponentRoster(manifest.CcrlList, manifest.CcrlSnapshot, selected.MoveToImmutable());
    }

    private static void RequireNotLink(FileSystemInfo item)
    {
        if (item.LinkTarget is not null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new RunnerException($"Cannot bundle symbolic link '{item.FullName}'.");
    }

    private static int? ReadVersion(JsonElement root, string property) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var version) ? version : null;

    private sealed record WireJob(int ProtocolVersion, int RulesVersion, string RunId, string Kind, WireSchedule Schedule,
        string Book, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WireSprt? Sprt = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WireGauntlet? Gauntlet = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Ponder = false)
    {
        public static WireJob FromJob(PreparedJob job)
        {
            var match = job.Match;
            var schedule = match.Schedule;
            var wireSchedule = new WireSchedule(schedule.TimeControl.Value, schedule.Rounds, schedule.EngineThreads, schedule.Concurrency,
                schedule.HashMegabytes);
            return match switch
            {
                MatchPlan.HeadToHead { Sprt: var bounds, Ponder: var ponder } => new WireJob(RemoteJobProtocol.ProtocolVersion, MatchPlan.RulesVersion,
                    job.Id.Value, "headToHead", wireSchedule, match.Book.Token,
                    Sprt: bounds is null ? null : new WireSprt(bounds.Mode, bounds.Elo0, bounds.Elo1), Ponder: ponder),
                MatchPlan.Gauntlet gauntlet => new WireJob(RemoteJobProtocol.ProtocolVersion, MatchPlan.RulesVersion, job.Id.Value,
                    "gauntlet", wireSchedule, match.Book.Token, Gauntlet: new WireGauntlet(gauntlet.AnchorMode, gauntlet.Simulations,
                        [.. gauntlet.Roster.Engines.Select(opponent => new WireOpponent(opponent.Id, opponent.PgnName, opponent.ReleaseIdentity,
                            opponent.Rating, opponent.Uncertainty, opponent.SupportsThreads, opponent.SupportsHash, opponent.UciOptions))])),
                _ => throw new RunnerException("Unknown remote match plan.")
            };
        }
    }

    private sealed record WireSchedule(string TimeControl, int Rounds, int EngineThreads, int Concurrency, int HashMegabytes);
    private sealed record WireSprt(SprtMode Mode, decimal Elo0, decimal Elo1);
    private sealed record WireGauntlet(AnchorMode AnchorMode, int Simulations, WireOpponent[] Opponents);
    private sealed record WireOpponent(string Id, string PgnName, string ReleaseIdentity, decimal Rating, decimal? Uncertainty,
        bool SupportsThreads, bool SupportsHash, ImmutableSortedDictionary<string, string> UciOptions);
}
