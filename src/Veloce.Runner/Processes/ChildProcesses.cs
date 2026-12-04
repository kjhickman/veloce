using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Veloce.Runner.Domain;

namespace Veloce.Runner.Processes;

internal sealed record ChildExit(int? Code, string? Signal, bool Canceled);
internal sealed record CapturedChild(ChildExit Exit, string StandardOutput, string StandardError);

internal interface IChildProcesses
{
    Task<CapturedChild> CaptureAsync(ProcessStartInfo start, CancellationToken ct, string? standardInput = null);
    Task<ChildExit> RunAsync(ProcessStartInfo start, CancellationToken ct);
    Task<ChildExit> StreamAsync(ProcessStartInfo start, Action<RunLine> onLine, CancellationToken ct);
}

internal sealed class ChildProcesses : IChildProcesses
{
    private static readonly TimeSpan InterruptGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    public async Task<CapturedChild> CaptureAsync(ProcessStartInfo start, CancellationToken ct, string? standardInput = null)
    {
        ct.ThrowIfCancellationRequested();
        start.UseShellExecute = false;
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.RedirectStandardInput = standardInput is not null;
        try
        {
            if (!ct.CanBeCanceled && standardInput is null)
            {
                var result = await Process.RunAndCaptureTextAsync(start, ct);
                return new CapturedChild(ToChildExit(result.ExitStatus), result.StandardOutput, result.StandardError);
            }

            using var process = Process.Start(start)!;
            using var drain = new CancellationTokenSource();
            var output = process.ReadAllTextAsync(drain.Token);
            var io = standardInput is null ? output : ReadWithInputAsync(process, standardInput, output, ct);
            var exit = await CompleteAsync(process, io, drain, ct);
            var (stdout, stderr) = await output;
            return new CapturedChild(exit, stdout, stderr);
        }
        catch (Win32Exception ex)
        {
            throw new RunnerException($"Cannot run '{start.FileName}': {ex.Message}", ex);
        }
    }

    public async Task<ChildExit> RunAsync(ProcessStartInfo start, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (start.RedirectStandardInput || start.RedirectStandardOutput || start.RedirectStandardError)
            throw new ArgumentException("Use CaptureAsync or StreamAsync for redirected output.", nameof(start));

        start.UseShellExecute = false;
        try
        {
            if (!ct.CanBeCanceled)
                return ToChildExit(await Process.RunAsync(start, ct));

            using var process = Process.Start(start)!;
            using var drain = new CancellationTokenSource();
            return await CompleteAsync(process, Task.CompletedTask, drain, ct);
        }
        catch (Win32Exception ex)
        {
            throw new RunnerException($"Cannot run '{start.FileName}': {ex.Message}", ex);
        }
    }

    public async Task<ChildExit> StreamAsync(ProcessStartInfo start, Action<RunLine> onLine, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (start.RedirectStandardInput)
            throw new ArgumentException("Use CaptureAsync to send redirected input.", nameof(start));

        start.UseShellExecute = false;
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        try
        {
            using var process = Process.Start(start)!;
            using var drain = new CancellationTokenSource();
            return await CompleteAsync(process, ReadLinesAsync(process, onLine, drain.Token), drain, ct);
        }
        catch (Win32Exception ex)
        {
            throw new RunnerException($"Cannot run '{start.FileName}': {ex.Message}", ex);
        }
    }

    private static async Task ReadLinesAsync(Process process, Action<RunLine> onLine, CancellationToken ct)
    {
        await foreach (var line in process.ReadAllLinesAsync(ct))
            onLine(new RunLine(line.Content, line.StandardError));
    }

    private static async Task<(string, string)> ReadWithInputAsync(Process process, string input,
        Task<(string, string)> output, CancellationToken ct)
    {
        try
        {
            await using var stdin = process.StandardInput;
            await stdin.WriteAsync(input.AsMemory(), ct);
        }
        catch (Exception ex) when (ct.IsCancellationRequested && ex is IOException or OperationCanceledException)
        {
        }

        return await output;
    }

    private static async Task<ChildExit> CompleteAsync(Process process, Task io, CancellationTokenSource drain,
        CancellationToken ct)
    {
        var exit = process.WaitForExitStatusAsync(drain.Token);
        var completion = Task.WhenAll(exit, io);
        try
        {
            var first = await Task.WhenAny(exit, io).WaitAsync(ct);
            await first;
            await completion.WaitAsync(ct);
            return ToChildExit(await exit);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!exit.IsCompleted && !OperatingSystem.IsWindows() && process.Signal(PosixSignal.SIGINT))
                await Task.WhenAny(exit, Task.Delay(InterruptGrace));

            KillTree(process, exit);
            await DrainAsync(process, completion, drain);
            return ToChildExit(await exit, canceled: true);
        }
        catch
        {
            KillTree(process, exit);
            await DrainAsync(process, completion, drain);
            throw;
        }
    }

    private static void KillTree(Process process, Task exit)
    {
        if (exit.IsCompletedSuccessfully)
            return;

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
        }
    }

    private static async Task DrainAsync(Process process, Task completion, CancellationTokenSource drain)
    {
        drain.CancelAfter(DrainTimeout);
        try
        {
            await completion.WaitAsync(drain.Token);
        }
        catch (OperationCanceledException ex) when (drain.IsCancellationRequested)
        {
            throw new RunnerException($"Timed out reaping or draining '{process.StartInfo.FileName}'.", ex);
        }
    }

    private static ChildExit ToChildExit(ProcessExitStatus status, bool canceled = false) =>
        new(status.ExitCode, status.Signal?.ToString(), canceled || status.Canceled);
}
