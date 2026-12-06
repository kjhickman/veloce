using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;

namespace Veloce.Runner.Remote;

internal sealed class RemoteJobClient(IChildProcesses processes, TimeProvider timeProvider)
{
    public static readonly TimeSpan RecoveryTimeout = TimeSpan.FromSeconds(60);

    public async Task<ExecutionEvidence> RunAsync(SshEndpoint ssh, JobBundle bundle, EvidenceFiles files, DateTimeOffset attachDeadline,
        Action<RunLine> onLine, CancellationToken ct)
    {
        var id = bundle.Id;
        WorkerReceipt? receipt = null;
        ChildExit? attachExit = null;
        Exception? transportError = null;
        Exception? recoveryError = null;
        var remaining = attachDeadline - timeProvider.GetUtcNow();
        bool deadlineElapsed;
        using var timeout = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, timeProvider);
        using var attach = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            if (remaining > TimeSpan.Zero)
            {
                await StageAsync(ssh, bundle, attach.Token);
                if (timeProvider.GetUtcNow() < attachDeadline)
                    attachExit = await processes.StreamAsync(ssh.Run($"{RemoteLayout.Script} run {id}"), onLine, attach.Token);
            }
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            transportError = ex;
        }
        finally
        {
            deadlineElapsed = timeout.IsCancellationRequested || timeProvider.GetUtcNow() >= attachDeadline;
            using var recovery = new CancellationTokenSource(RecoveryTimeout, timeProvider);
            try
            {
                receipt = await RecoverAsync(ssh, id, files,
                    attachExit is null || !MatchValidation.Succeeded(attachExit) || ct.IsCancellationRequested, recovery.Token);
            }
            catch (Exception ex) when (IsTransferFailure(ex))
            {
                recoveryError = ex;
            }
        }

        ct.ThrowIfCancellationRequested();
        if (deadlineElapsed && receipt?.Stop != WorkerStop.Finished)
            throw new RunnerException($"Remote attach deadline elapsed for run '{id}' without verified finished evidence.", recoveryError ?? transportError);

        if (receipt is not null)
            return new ExecutionEvidence(files, receipt);

        var diagnostic = string.Join(" ", new[]
        {
            transportError?.Message,
            attachExit is not null && !MatchValidation.Succeeded(attachExit) ? $"SSH attach ended with {Describe(attachExit)}." : null,
            recoveryError?.Message
        }.OfType<string>());
        throw new RunnerException($"Remote run '{id}' did not return verified evidence. {diagnostic}".TrimEnd(), recoveryError ?? transportError);
    }

    private async Task StageAsync(SshEndpoint ssh, JobBundle bundle, CancellationToken ct)
    {
        string? failure = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var upload = await processes.CaptureAsync(ssh.Upload(bundle.Path, RemoteLayout.StagedUpload(bundle.Id, attempt)), ct);
            ct.ThrowIfCancellationRequested();
            if (!MatchValidation.Succeeded(upload.Exit))
            {
                failure = $"SCP upload ended with {Describe(upload.Exit)}. {upload.StandardError.Trim()}".TrimEnd();
                continue;
            }

            var number = attempt.ToString(CultureInfo.InvariantCulture);
            var stage = await processes.CaptureAsync(ssh.Run($"{RemoteLayout.Script} stage {bundle.Id} {number}"), ct);
            ct.ThrowIfCancellationRequested();
            if (MatchValidation.Succeeded(stage.Exit))
                return;

            failure = $"Remote job staging ended with {Describe(stage.Exit)}. {stage.StandardError.Trim()}".TrimEnd();
        }

        throw new RunnerException($"Cannot stage remote run '{bundle.Id}' on '{ssh.Address}'. {failure}");
    }

    private async Task<WorkerReceipt> RecoverAsync(SshEndpoint ssh, RunId id, EvidenceFiles files, bool salvage, CancellationToken ct)
    {
        var (status, error) = await DownloadAsync(ssh, id, files.Status, ct);
        if (status is null)
        {
            var salvaged = new List<string>();
            if (salvage)
            {
                foreach (var (source, salvagedName) in new[]
                {
                    (files.FastchessLog, "fastchess.salvaged.log"),
                    (files.Pgn, "games.salvaged.pgn")
                })
                {
                    try
                    {
                        var (partial, _) = await DownloadAsync(ssh, id, source, ct);
                        if (partial is not null)
                        {
                            var target = Path.Combine(files.Root, salvagedName);
                            File.Move(partial, target, overwrite: true);
                            salvaged.Add(target);
                        }
                    }
                    catch (Exception ex) when (IsTransferFailure(ex))
                    {
                    }
                }
            }

            var suffix = salvaged.Count > 0 ? $" Salvaged unverified diagnostics: {string.Join(", ", salvaged)}." : "";
            throw new RunnerException(error + suffix);
        }

        var receipt = await ReceiptFile.ReadAsync(status, files, id, ct);
        foreach (var (digest, destination) in ReceiptFile.ResolveArtifacts(new ExecutionEvidence(files, receipt)))
        {
            var (partial, diagnostic) = await DownloadAsync(ssh, id, destination, ct);
            if (partial is null)
                throw new RunnerException(diagnostic);

            await ReceiptFile.VerifyArtifactAsync(digest, partial, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(partial, destination);
        }

        ct.ThrowIfCancellationRequested();
        File.Move(status, files.Status);
        return receipt;
    }

    private async Task<(string? Partial, string Diagnostic)> DownloadAsync(SshEndpoint ssh, RunId id, string destination, CancellationToken ct)
    {
        var name = Path.GetFileName(destination);
        var remote = RemoteLayout.Artifact(id, name);
        var diagnostic = "";
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var partial = $"{destination}.partial.{Guid.NewGuid():N}";
            var download = await processes.CaptureAsync(ssh.Download(remote, partial), ct);
            ct.ThrowIfCancellationRequested();
            if (MatchValidation.Succeeded(download.Exit) && File.Exists(partial))
                return (partial, "");

            diagnostic = $"SCP ended with {Describe(download.Exit)} without a complete file. {download.StandardError.Trim()}".TrimEnd();
        }

        return (null, $"Cannot recover '{name}' from '{ssh.Address}'. {diagnostic}");
    }

    private static string Describe(ChildExit exit) => exit.Canceled ? "cancellation"
        : exit.Code is { } code ? $"exit {code.ToString(CultureInfo.InvariantCulture)}" : exit.Signal ?? "unknown status";

    private static bool IsTransferFailure(Exception ex) => ex is RunnerException or OperationCanceledException or IOException or UnauthorizedAccessException;
}
