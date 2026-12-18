using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Veloce.Runner.Domain;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Spsa;

internal sealed record SpsaPlan(
    int SchemaVersion,
    string RunId,
    DateTimeOffset PlannedAt,
    LaunchSource Source,
    bool Dirty,
    ImmutableArray<SpsaParameter> Parameters,
    SpsaGains Gains,
    ulong Seed,
    int BatchPairs,
    string TimeControl,
    int HashMegabytes,
    string Book,
    int RulesVersion)
{
    public const int CurrentSchemaVersion = 1;

    [JsonIgnore]
    public OpeningBook OpeningBook => OpeningBook.ParseToken(Book);

    public ImmutableArray<string> Render()
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        lines.Add($"Launch plan: {SpsaRunFolder.Kind} {RunId}");
        lines.AddRange(LaunchRows.Sources(Source, Dirty, null, [], []));
        Row("games", Invariant($"{2 * Gains.ScheduledPairs} ({Gains.ScheduledPairs} pairs in batches of {BatchPairs}, one perturbation per batch)"));
        Row("threads", Invariant($"{SpsaBatch.EngineThreads} per engine"));
        Row("hash", Invariant($"{HashMegabytes} MB"));
        Row("tc", TimeControl);
        Row("book", OpeningBook.Describe());
        Row("spsa", Invariant($"learning rate {Gains.LearningRate}, alpha {Gains.Alpha}, gamma {Gains.Gamma}, A {Gains.Stability:0.#}, step range/{SpsaGains.StepsPerRange} at k 1, seed {Seed}"));
        Row("parameters", Invariant($"{Parameters.Length} from the tuning build's uci reply"));
        foreach (var parameter in Parameters)
            lines.Add(Invariant($"    {parameter.Name} start {parameter.Start}, range {parameter.Min}..{parameter.Max}")
                + (parameter.Start == parameter.Default ? "" : Invariant($" (default {parameter.Default})")));

        return lines.ToImmutable();

        void Row(string label, string value) => lines.Add(LaunchRows.Row(label, value));
    }

    public bool IsValidFor(RunId id)
    {
        if (SchemaVersion != CurrentSchemaVersion || RunId != id.Value || Parameters.IsDefaultOrEmpty
            || Parameters.Any(parameter => parameter is not { IsValid: true }) || !Gains.IsValid || BatchPairs < 1 || HashMegabytes < 1)
            return false;

        try
        {
            _ = OpeningBook;
            _ = Domain.TimeControl.Parse(TimeControl);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or UsageException)
        {
            return false;
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

internal enum SpsaStop { ReachedCap, Canceled, LeaseEnding, Failed }

internal sealed record SpsaSessionEnd(DateTimeOffset At, SpsaStop Stop, string? Diagnostic);

internal sealed record SpsaSession(
    int Number,
    RunnerProcess Runner,
    DateTimeOffset StartedAt,
    LaunchTarget Target,
    int Concurrency,
    bool ConcurrencyAuto,
    long PairCap,
    long LogStart,
    SpsaSessionEnd? End = null)
{
    [JsonIgnore]
    public bool IsValid => Number >= 1 && Concurrency >= 1 && PairCap >= 1 && LogStart >= 0 && Target.Cores >= 1
        && (Target.LeaseSeconds is null) == (Target.WorstCaseUsd is null)
        && (End is null || (End.Stop == SpsaStop.Failed) == (End.Diagnostic is not null));

    public ImmutableArray<string> Render(SpsaPlan plan, SpsaProgress progress)
    {
        var slots = SpsaMath.PartitionSlots(Concurrency, PairCap, plan.BatchPairs);
        return
        [
            LaunchRows.Row("session", string.Create(CultureInfo.InvariantCulture,
                $"{Number}, from {2 * progress.PairsApplied} of {2 * PairCap} games")),
            LaunchRows.Row("concurrency", string.Create(CultureInfo.InvariantCulture,
                $"{Concurrency}{(ConcurrencyAuto ? " (auto)" : "")}, {slots.Length} {(slots.Length == 1 ? "batch" : "batches")} in flight on {slots.Sum()} game slots")),
            .. Target.Rows()
        ];
    }
}

internal sealed record SpsaBatchRecord(
    long Index,
    long K,
    int Pairs,
    int Concurrency,
    ImmutableArray<int> Signs,
    ImmutableArray<int> Plus,
    ImmutableArray<int> Minus,
    BatchScore Score,
    double Seconds);

internal sealed record SpsaJournalEntry(
    int Session,
    DateTimeOffset At,
    SpsaBatchRecord? Batch,
    long PairsApplied,
    long NextBatch,
    BatchScore TotalScore,
    ImmutableArray<double> Theta)
{
    [JsonIgnore]
    public bool IsValid => Session >= 1 && PairsApplied >= 0 && NextBatch >= 0 && TotalScore is not null && !Theta.IsDefaultOrEmpty
        && Theta.All(double.IsFinite)
        && (Batch is null || (Batch.Score is not null && !Batch.Signs.IsDefault && !Batch.Plus.IsDefault && !Batch.Minus.IsDefault));
}

internal sealed record SpsaProgress(ImmutableArray<double> Theta, long PairsApplied, long NextBatch, BatchScore TotalScore)
{
    public static SpsaProgress From(SpsaPlan plan, ImmutableArray<SpsaJournalEntry> journal)
    {
        if (journal.IsEmpty)
            return new SpsaProgress(SpsaMath.Start(plan.Parameters), 0, 0, BatchScore.Zero);

        var last = journal[^1];
        return last.Theta.Length == plan.Parameters.Length
            ? new SpsaProgress(last.Theta, last.PairsApplied, last.NextBatch, last.TotalScore)
            : throw new RunnerException(string.Create(CultureInfo.InvariantCulture,
                $"The journal of SPSA tune '{plan.RunId}' holds {last.Theta.Length} values, but its plan has {plan.Parameters.Length} parameters."));
    }
}

internal sealed class SpsaRunFolder
{
    public const string Kind = "spsa";

    private SpsaRunFolder(string root, RunId id)
    {
        Root = root;
        Id = id;
    }

    public RunId Id { get; }
    public string Root { get; }
    public string SourceRoot => Path.Combine(Root, "source");
    public string LogPath => Path.Combine(Root, "run.log");

    private string PlanPath => Path.Combine(Root, "plan.json");
    private string SessionPath => Path.Combine(Root, "session.json");
    private string JournalPath => Path.Combine(Root, "journal.ndjson");

    public static SpsaRunFolder Create(Repository repo, RunId id) => new(Directory.CreateDirectory(PathFor(repo, id)).FullName, id);

    public static SpsaRunFolder Open(Repository repo, RunId id)
    {
        var root = PathFor(repo, id);
        return Directory.Exists(root) ? new SpsaRunFolder(root, id) : throw new RunnerException($"No SPSA tune '{id}' at '{root}'.");
    }

    public static SpsaRunFolder At(string folder, RunId id) => new(folder, id);

    public void ImportSource(string snapshotRoot)
    {
        var partial = SourceRoot + ".partial";
        if (Directory.Exists(partial))
            Directory.Delete(partial, recursive: true);

        foreach (var file in Directory.EnumerateFiles(snapshotRoot, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(partial, Path.GetRelativePath(snapshotRoot, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        Directory.Move(partial, SourceRoot);
    }

    public SpsaPlan? ReadPlan() => ReadJson<SpsaPlan>(PlanPath) is { } plan && plan.IsValidFor(Id) ? plan : null;

    public void WritePlan(SpsaPlan plan)
    {
        if (File.Exists(PlanPath))
            throw new RunnerException($"SPSA tune '{Id}' already has a plan.");

        WriteJson(PlanPath, plan, overwrite: false);
    }

    public SpsaSession? ReadSession() => ReadJson<SpsaSession>(SessionPath) is { IsValid: true } session ? session : null;

    public ImmutableArray<SpsaJournalEntry> ReadJournal()
    {
        byte[] bytes;
        try
        {
            bytes = ReadShared(JournalPath);
        }
        catch (FileNotFoundException)
        {
            return [];
        }

        var complete = bytes.AsSpan(0, CompleteLength(bytes));
        var entries = ImmutableArray.CreateBuilder<SpsaJournalEntry>();
        while (!complete.IsEmpty)
        {
            var end = complete.IndexOf((byte)'\n');
            try
            {
                var entry = JsonSerializer.Deserialize<SpsaJournalEntry>(complete[..end], StrictJson.Options);
                entries.Add(entry is { IsValid: true } ? entry : throw new JsonException("The entry is incomplete."));
            }
            catch (JsonException ex)
            {
                throw new RunnerException(string.Create(CultureInfo.InvariantCulture,
                    $"Line {entries.Count + 1} of journal '{JournalPath}' is not a valid entry. {ex.Message}"), ex);
            }

            complete = complete[(end + 1)..];
        }

        return entries.ToImmutable();
    }

    public (RunLogScan Scan, DateTimeOffset? LastOutputAt) ScanSessionLog(SpsaSession session)
    {
        try
        {
            using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var lastWrite = new DateTimeOffset(File.GetLastWriteTimeUtc(stream.SafeFileHandle), TimeSpan.Zero);
            if (stream.Length <= session.LogStart)
                return (RunLogScan.Empty, null);

            stream.Seek(session.LogStart, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            return (RunLog.Scan(Lines(reader)), lastWrite);
        }
        catch (FileNotFoundException)
        {
            return (RunLogScan.Empty, null);
        }

        static IEnumerable<string> Lines(StreamReader reader)
        {
            while (reader.ReadLine() is { } line)
                yield return line;
        }
    }

    public SpsaSessionWriter BeginSession(RunnerProcess runner, DateTimeOffset now, LaunchTarget target, int concurrency,
        bool concurrencyAuto, long pairCap, Action<RunLine> echo)
    {
        var previous = ReadSession();
        if (previous is { End: null } && previous.Runner.IsAlive())
            throw new RunnerException(string.Create(CultureInfo.InvariantCulture,
                $"SPSA tune '{Id}' is still running (runner pid {previous.Runner.Id})."));

        TruncateTornJournalLine();
        var log = new StreamWriter(new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        try
        {
            var session = new SpsaSession((previous?.Number ?? 0) + 1, runner, now, target, concurrency, concurrencyAuto, pairCap,
                log.BaseStream.Length);
            WriteSession(session);
            return new SpsaSessionWriter(this, session, log, new FileStream(JournalPath, FileMode.Append, FileAccess.Write, FileShare.Read), echo);
        }
        catch
        {
            log.Dispose();
            throw;
        }
    }

    internal void WriteSession(SpsaSession session) => WriteJson(SessionPath, session, overwrite: true);

    private void TruncateTornJournalLine()
    {
        if (!File.Exists(JournalPath))
            return;

        using var stream = new FileStream(JournalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var complete = CompleteLength(bytes);
        if (complete == bytes.Length)
            return;

        stream.SetLength(complete);
        stream.Flush(flushToDisk: true);
    }

    private static int CompleteLength(ReadOnlySpan<byte> journal) => journal.LastIndexOf((byte)'\n') + 1;

    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static T? ReadJson<T>(string path) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(ReadShared(path), StrictJson.Options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void WriteJson<T>(string path, T value, bool overwrite)
    {
        var partial = path + ".partial";
        using (var stream = new FileStream(partial, FileMode.Create, FileAccess.Write))
            JsonSerializer.Serialize(stream, value, StrictJson.Options);

        File.Move(partial, path, overwrite);
    }

    private static string PathFor(Repository repo, RunId id) => Path.Combine(ResultStore.ResultsDirectory(repo), Kind, id.Value);
}

internal sealed class SpsaSessionWriter(SpsaRunFolder folder, SpsaSession session, StreamWriter log, FileStream journal, Action<RunLine> echo)
    : IAsyncDisposable
{
    public SpsaSession Session { get; private set; } = session;

    public void Log(RunLine line)
    {
        RunLog.WritePrefixed(log, line.IsError ? RunLog.ErrPrefix : RunLog.OutPrefix, line.Text);
        echo(line);
    }

    public void Diagnostic(string text)
    {
        RunLog.WritePrefixed(log, RunLog.RunnerPrefix, text);
        echo(new RunLine(text, false));
    }

    public void Append(SpsaJournalEntry entry)
    {
        journal.Write([.. JsonSerializer.SerializeToUtf8Bytes(entry, StrictJson.Options), (byte)'\n']);
        journal.Flush(flushToDisk: true);
    }

    public void End(DateTimeOffset at, SpsaStop stop, string? diagnostic = null)
    {
        Session = Session with { End = new SpsaSessionEnd(at, stop, diagnostic) };
        folder.WriteSession(Session);
    }

    public async ValueTask DisposeAsync()
    {
        await journal.DisposeAsync();
        await log.DisposeAsync();
    }
}
