using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Veloce.Runner.Domain;

namespace Veloce.Runner.Processes;

internal sealed record ChildExit(int? Code, string? Signal, bool Canceled);
internal sealed record CapturedChild(ChildExit Exit, string StandardOutput, string StandardError);

internal interface IChildConversation : IAsyncDisposable
{
    string StandardError { get; }
    Task SendAsync(string line, CancellationToken ct);
    Task<string?> ReadLineAsync(CancellationToken ct);
    Task<ChildExit> CloseAsync(CancellationToken ct);
}

internal interface IChildProcesses
{
    Task<CapturedChild> CaptureAsync(ProcessStartInfo start, CancellationToken ct, string? standardInput = null);
    Task<ChildExit> StreamAsync(ProcessStartInfo start, Action<RunLine> onLine, CancellationToken ct);
    IChildConversation Converse(ProcessStartInfo start);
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

    public IChildConversation Converse(ProcessStartInfo start)
    {
        start.UseShellExecute = false;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        try
        {
            return new Conversation(Process.Start(start)!);
        }
        catch (Win32Exception ex)
        {
            throw new RunnerException($"Cannot run '{start.FileName}': {ex.Message}", ex);
        }
    }

    private sealed class Conversation : IChildConversation
    {
        private readonly Process process;
        private readonly CancellationTokenSource errorDrain = new();
        private readonly Task<string> standardError;
        private bool disposed;

        public Conversation(Process process)
        {
            this.process = process;
            standardError = ReadStandardErrorAsync(process, errorDrain.Token);
        }

        public string StandardError => standardError.IsCompletedSuccessfully ? standardError.Result : "";

        public async Task SendAsync(string line, CancellationToken ct)
        {
            try
            {
                await process.StandardInput.WriteLineAsync(line.AsMemory(), ct);
                await process.StandardInput.FlushAsync(ct);
            }
            catch (IOException ex)
            {
                try
                {
                    await standardError.WaitAsync(DrainTimeout, ct);
                }
                catch (TimeoutException)
                {
                }

                throw new RunnerException($"Cannot send '{line}' to '{process.StartInfo.FileName}': {ex.Message} {StandardError}".TrimEnd(), ex);
            }
        }

        public Task<string?> ReadLineAsync(CancellationToken ct) => process.StandardOutput.ReadLineAsync(ct).AsTask();

        public async Task<ChildExit> CloseAsync(CancellationToken ct)
        {
            process.StandardInput.Close();
            await process.StandardOutput.ReadToEndAsync(ct);
            var exit = await process.WaitForExitStatusAsync(ct);
            await standardError.WaitAsync(ct);
            return ToChildExit(exit);
        }

        public async ValueTask DisposeAsync()
        {
            if (disposed)
                return;

            disposed = true;
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }

                using var reap = new CancellationTokenSource(DrainTimeout);
                try
                {
                    await process.WaitForExitAsync(reap.Token);
                }
                catch (OperationCanceledException) when (reap.IsCancellationRequested)
                {
                }
            }

            errorDrain.Cancel();
            process.Dispose();
            try
            {
                await standardError.WaitAsync(DrainTimeout);
            }
            catch (TimeoutException)
            {
            }

            errorDrain.Dispose();
        }

        private static async Task<string> ReadStandardErrorAsync(Process process, CancellationToken ct)
        {
            try
            {
                return (await process.StandardError.ReadToEndAsync(ct)).Trim();
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException)
            {
                return "";
            }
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
