using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Speed;

namespace Veloce.Runner.Spsa;

internal sealed class LocalSpsaMachine(IChildProcesses processes, string fastchess, string engine, string book, string scratch) : ISpsaMachine
{
    public string EnginePath => engine;
    public string BookPath => book;
    public DateTimeOffset? Deadline => null;
    public TimeSpan LaunchSpacing => TimeSpan.Zero;

    public Task RequireBookAsync(OpeningBook pinned, CancellationToken ct) => TournamentWorker.RequireBookAsync(pinned, book, ct);

    public Task<ChildExit> CheckComplianceAsync(Action<RunLine> onLine, CancellationToken ct) =>
        processes.StreamAsync(new ProcessStartInfo(fastchess, ["--compliance", engine]) { WorkingDirectory = scratch }, onLine, ct);

    public IChildConversation StartEngine() => processes.Converse(new ProcessStartInfo(engine));

    public async Task<SpsaBatchOutput> RunBatchAsync(long batch, ImmutableArray<string> arguments, CancellationToken ct)
    {
        var directory = Path.Combine(scratch, "batches", batch.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        try
        {
            var start = new ProcessStartInfo(fastchess) { WorkingDirectory = directory };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);

            var played = await processes.CaptureAsync(start, ct);
            var pgn = Path.Combine(directory, SpsaBatch.PgnFile);
            return new SpsaBatchOutput(played.Exit, played.StandardOutput, played.StandardError,
                File.Exists(pgn) ? await File.ReadAllTextAsync(pgn, CancellationToken.None) : "");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

internal sealed class SshSpsaMachine(IChildProcesses processes, RemoteMachine machine, RunId id, OpeningBook book) : ISpsaMachine
{
    public const string PgnMarker = "==== veloce spsa batch pgn ====";

    public string EnginePath => RemoteLayout.Artifact(id, "candidate/Veloce.Uci");
    public string BookPath => RemoteLayout.BookPath(RemoteLayout.ImageRoot, book);
    public DateTimeOffset? Deadline => machine.AttachDeadline;
    public TimeSpan LaunchSpacing => TimeSpan.FromMilliseconds(250);

    public async Task RequireBookAsync(OpeningBook pinned, CancellationToken ct)
    {
        var hash = await processes.CaptureAsync(machine.Ssh.Run(RemoteShell.Exec("sha256sum", ["--", BookPath])), ct);
        ct.ThrowIfCancellationRequested();
        if (!MatchValidation.Succeeded(hash.Exit))
            throw new RunnerException($"Opening book {pinned.File} is not on '{machine.Ssh.Address}' at '{BookPath}' ({BenchProcedures.Describe(hash.Exit)}). {hash.StandardError.Trim()}".TrimEnd());
        if (hash.StandardOutput.Split(' ', 2)[0] != pinned.Sha256)
            throw new RunnerException($"Opening book '{BookPath}' on '{machine.Ssh.Address}' does not match the pinned SHA-256 of {pinned.File}.");
    }

    public Task<ChildExit> CheckComplianceAsync(Action<RunLine> onLine, CancellationToken ct) =>
        processes.StreamAsync(machine.Ssh.Run(RemoteShell.Exec(RemoteLayout.Fastchess, ["--compliance", EnginePath])), onLine, ct);

    public IChildConversation StartEngine() => processes.Converse(machine.Ssh.Run(RemoteShell.Exec(EnginePath, [])));

    public async Task<SpsaBatchOutput> RunBatchAsync(long batch, ImmutableArray<string> arguments, CancellationToken ct)
    {
        var played = await processes.CaptureAsync(machine.Ssh.Run(BatchCommand(id, batch, arguments)), ct);
        var marker = played.StandardOutput.LastIndexOf("\n" + PgnMarker + "\n", StringComparison.Ordinal);
        return marker < 0
            ? new SpsaBatchOutput(played.Exit, played.StandardOutput, played.StandardError, "")
            : new SpsaBatchOutput(played.Exit, played.StandardOutput[..marker], played.StandardError,
                played.StandardOutput[(marker + PgnMarker.Length + 2)..]);
    }

    internal static string BatchCommand(RunId id, long batch, ImmutableArray<string> arguments)
    {
        var directory = RemoteShell.Quote(RemoteLayout.Artifact(id, string.Create(CultureInfo.InvariantCulture, $"batches/{batch}")));
        var fastchess = string.Join(' ', arguments.Prepend(RemoteLayout.Fastchess).Select(RemoteShell.Quote));
        return $"mkdir -p {directory} && cd {directory} || exit 1; {fastchess}; rc=$?; "
            + $"printf '\\n%s\\n' {RemoteShell.Quote(PgnMarker)}; cat {SpsaBatch.PgnFile} 2>/dev/null; cd / && rm -rf {directory}; exit $rc";
    }
}

internal static partial class TuningBuildOptions
{
    public const string Prefix = "Tune_";

    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(60);

    public static async Task<ImmutableArray<SpsaParameter>> ReadAsync(ISpsaMachine machine, TimeProvider time, CancellationToken ct)
    {
        await using var engine = machine.StartEngine();
        using var limit = new CancellationTokenSource(ReplyTimeout, time);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        var reply = new List<string>();
        try
        {
            await engine.SendAsync("uci", waiting.Token);
            while (await engine.ReadLineAsync(waiting.Token) is { } line)
            {
                if (line.Trim() == "uciok")
                    return Parse(reply);

                reply.Add(line);
            }
        }
        catch (OperationCanceledException ex) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new RunnerException(string.Create(CultureInfo.InvariantCulture,
                $"The engine did not answer 'uci' within {ReplyTimeout.TotalSeconds:0} seconds."), ex);
        }

        throw new RunnerException($"The engine closed before answering 'uci'. {engine.StandardError}".TrimEnd());
    }

    public static ImmutableArray<SpsaParameter> Parse(IEnumerable<string> uciReply)
    {
        var parameters = ImmutableArray.CreateBuilder<SpsaParameter>();
        foreach (var line in uciReply.Select(line => line.Trim()).Where(line => line.StartsWith("option name " + Prefix, StringComparison.Ordinal)))
        {
            var parameter = SpinOption().Match(line) is { Success: true } spin
                && int.TryParse(spin.Groups[2].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var @default)
                && int.TryParse(spin.Groups[3].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var min)
                && int.TryParse(spin.Groups[4].ValueSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var max)
                ? new SpsaParameter(spin.Groups[1].Value, @default, min, max, @default)
                : null;
            if (parameter is not { IsValid: true } || parameters.Any(known => known.Name == parameter.Name))
                throw new RunnerException($"The tuning build declares a tunable the runner cannot tune: '{line}'.");

            parameters.Add(parameter);
        }

        return parameters.Count > 0 ? parameters.ToImmutable()
            : throw new RunnerException($"The engine declares no {Prefix} options, so it is not a tuning build.");
    }

    public static ImmutableArray<SpsaParameter> Select(ImmutableArray<SpsaParameter> declared, ImmutableArray<string> only,
        ImmutableArray<KeyValuePair<string, int>> starts)
    {
        var unknown = only.Concat(starts.Select(start => start.Key)).Where(name => declared.All(parameter => parameter.Name != name))
            .Distinct(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
            throw new UsageException($"The tuning build declares no {string.Join(", ", unknown)}. It declares: {string.Join(", ", declared.Select(parameter => parameter.Name))}.");

        var selected = only.IsEmpty ? declared : [.. declared.Where(parameter => only.Contains(parameter.Name))];
        foreach (var (name, value) in starts)
        {
            var parameter = declared.Single(parameter => parameter.Name == name);
            if (!selected.Contains(parameter))
                throw new UsageException($"--start {name} needs {name} in --only.");
            if (value < parameter.Min || value > parameter.Max)
                throw new UsageException(string.Create(CultureInfo.InvariantCulture,
                    $"--start {name}={value} is outside {parameter.Min}..{parameter.Max}."));

            selected = selected.Replace(parameter, parameter with { Start = value });
        }

        return selected;
    }

    public static void Require(ImmutableArray<SpsaParameter> declared, ImmutableArray<SpsaParameter> planned)
    {
        foreach (var parameter in planned)
            if (declared.FirstOrDefault(candidate => candidate.Name == parameter.Name) is not { } found
                || (found.Default, found.Min, found.Max) != (parameter.Default, parameter.Min, parameter.Max))
                throw new RunnerException(string.Create(CultureInfo.InvariantCulture,
                    $"The tuning build does not declare {parameter.Name} as planned (default {parameter.Default}, range {parameter.Min}..{parameter.Max})."));
    }

    [GeneratedRegex(@"^option name (\S+) type spin default (-?\d+) min (-?\d+) max (-?\d+)$")]
    private static partial Regex SpinOption();
}
