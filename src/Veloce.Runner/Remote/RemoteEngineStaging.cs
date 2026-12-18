using System.Collections.Immutable;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Speed;

namespace Veloce.Runner.Remote;

internal static class RemoteShell
{
    public static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    public static string Exec(string executable, ImmutableArray<string> arguments, IReadOnlyDictionary<string, string>? environment = null)
    {
        var tokens = new List<string> { "exec" };
        if (environment is { Count: > 0 })
        {
            tokens.Add("env");
            foreach (var (name, value) in environment)
                tokens.Add(Quote($"{name}={value}"));
        }

        tokens.Add(Quote(executable));
        foreach (var argument in arguments)
            tokens.Add(Quote(argument));

        return string.Join(' ', tokens);
    }
}

internal static class RemoteEngineStaging
{
    public static async Task<T> WithStagedEnginesAsync<T>(IChildProcesses processes, TimeProvider time, RemoteMachine machine, RunId id,
        string engines, bool withBaseline, string scratch, string label, Func<CancellationToken, Task<T>> body, CancellationToken ct)
    {
        var remaining = machine.AttachDeadline - time.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
            throw new RunnerException($"Remote {label} '{id}' reached the lease attach deadline before starting. Rerun with a larger --max-seconds.");

        var localArchive = Path.Combine(scratch, $"{id}.engines.tar.gz");
        var remoteArchive = $"{RemoteLayout.WorkRoot}/{id}.engines.tar.gz";
        var remoteDir = $"{RemoteLayout.WorkRoot}/{id}";
        using var limit = new CancellationTokenSource(remaining, time);
        using var attached = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            await RemoteJobProtocol.PackEnginesAsync(engines, withBaseline, localArchive, attached.Token);

            var upload = await processes.CaptureAsync(machine.Ssh.Upload(localArchive, remoteArchive), attached.Token);
            attached.Token.ThrowIfCancellationRequested();
            if (!MatchValidation.Succeeded(upload.Exit))
                throw new RunnerException($"Cannot upload engines to '{machine.Ssh.Address}' ({BenchProcedures.Describe(upload.Exit)}). {upload.StandardError.Trim()}".TrimEnd());

            var extract = await processes.CaptureAsync(
                machine.Ssh.Run($"mkdir -p {remoteDir} && tar -xzf {remoteArchive} -C {remoteDir} && rm -f {remoteArchive}"),
                attached.Token);
            attached.Token.ThrowIfCancellationRequested();
            if (!MatchValidation.Succeeded(extract.Exit))
                throw new RunnerException($"Cannot extract engines on '{machine.Ssh.Address}' ({BenchProcedures.Describe(extract.Exit)}). {extract.StandardError.Trim()}".TrimEnd());

            var stop = await processes.CaptureAsync(machine.Ssh.Run(RemoteLayout.StopStageWatchdog), attached.Token);
            attached.Token.ThrowIfCancellationRequested();
            if (stop.Exit is not { Code: 0 or 5, Signal: null, Canceled: false })
                throw new RunnerException($"Cannot stop the stage watchdog on '{machine.Ssh.Address}' ({BenchProcedures.Describe(stop.Exit)}). Refusing to start the {label}. {stop.StandardError.Trim()}".TrimEnd());

            return await body(attached.Token);
        }
        catch (OperationCanceledException ex) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new RunnerException($"Remote {label} '{id}' reached the lease attach deadline. Rerun with a larger --max-seconds.", ex);
        }
        finally
        {
            File.Delete(localArchive);
        }
    }
}
