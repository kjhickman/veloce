using System.Diagnostics;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;

namespace Veloce.Runner.Fly;

internal sealed class FlyHost(ExecutionProfile profile, FlyJobLocation location, FlyMachines fly, IChildProcesses processes,
    TimeProvider timeProvider) : IExecutionHost
{
    private static readonly TimeSpan RecoveryTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TeardownTimeout = TimeSpan.FromSeconds(45);

    public ExecutionProfile Profile { get; } = profile;

    public async Task<ExecutionEvidence> ExecuteAsync(PreparedJob job, EvidenceFiles files, Action<RunLine> onLine, CancellationToken ct)
    {
        var deadline = timeProvider.GetUtcNow().AddSeconds(location.MaxSeconds);
        var attachDeadline = deadline.AddSeconds(-120);
        var machineName = FlyMachines.FormatOwnedMachineName(deadline, job.Id);
        var scratch = Directory.CreateTempSubdirectory("veloce-fly-");
        try
        {
            if (location.StaleImage)
                onLine(new RunLine("Warning: Pinned Fly image was built from different runner inputs. Run 'just fly-build-image' to update it.", true));

            var bundle = await RemoteJobProtocol.PackAsync(job, scratch.FullName, ct);
            await fly.EnsureAppAsync(location.App, ct);

            RunnerMachine? machine = null;
            WorkerReceipt? receipt = null;
            ChildExit? attachExit = null;
            Exception? transportError = null;
            Exception? recoveryError = null;
            var watchdogExpired = false;
            try
            {
                try
                {
                    machine = await fly.StartAsync(location, machineName, ct, onLine);
                    await fly.WaitForSshAsync(location.App, machine, ct);
                    await StageAsync(job.Id, machine, bundle, ct);

                    var remaining = attachDeadline - timeProvider.GetUtcNow();
                    if (remaining <= TimeSpan.Zero)
                    {
                        watchdogExpired = true;
                    }
                    else
                    {
                        using var timeout = new CancellationTokenSource(remaining, timeProvider);
                        using var attach = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                        try
                        {
                            attachExit = await processes.StreamAsync(SshCommand(machine, $"/opt/veloce/remote-job.sh run {job.Id}"), onLine, attach.Token);
                        }
                        finally
                        {
                            watchdogExpired = timeout.IsCancellationRequested || timeProvider.GetUtcNow() >= attachDeadline;
                        }
                    }
                }
                catch (Exception ex) when (IsTransferFailure(ex))
                {
                    transportError = ex;
                }
                finally
                {
                    if (machine is not null)
                    {
                        using var recovery = new CancellationTokenSource(RecoveryTimeout, timeProvider);
                        try
                        {
                            receipt = await RecoverAsync(job.Id, machine, files,
                                attachExit is null || !MatchValidation.Succeeded(attachExit) || ct.IsCancellationRequested, recovery.Token);
                        }
                        catch (Exception ex) when (IsTransferFailure(ex))
                        {
                            recoveryError = ex;
                        }
                    }
                }
            }
            finally
            {
                using var teardown = new CancellationTokenSource(TeardownTimeout, timeProvider);
                await fly.DestroyOwnedAsync(location.App, machineName, machine, teardown.Token);
                ct.ThrowIfCancellationRequested();
            }

            if (watchdogExpired && receipt?.Stop != WorkerStop.Finished)
                throw new RunnerException($"Fly watchdog attach deadline elapsed for run '{job.Id}' without verified finished evidence.", recoveryError ?? transportError);

            if (receipt is not null)
                return new ExecutionEvidence(files, receipt);

            var diagnostic = string.Join(" ", new[]
            {
                transportError?.Message,
                attachExit is not null && !MatchValidation.Succeeded(attachExit) ? $"Fly SSH attach ended with {Describe(attachExit)}." : null,
                recoveryError?.Message
            }.OfType<string>());
            throw new RunnerException($"Fly run '{job.Id}' did not return verified evidence. {diagnostic}".TrimEnd(), recoveryError ?? transportError);
        }
        finally
        {
            try
            {
                scratch.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                onLine(new RunLine($"Cannot remove Fly bundle directory '{scratch.FullName}': {ex.Message}", true));
            }
        }
    }

    private async Task StageAsync(RunId id, RunnerMachine machine, string bundle, CancellationToken ct)
    {
        string? failure = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var number = attempt.ToString(CultureInfo.InvariantCulture);
            var partial = $"/work/{id}.{number}.tar.gz.partial";
            var upload = await processes.CaptureAsync(SftpCommand(machine, "put", bundle, partial), ct);
            ct.ThrowIfCancellationRequested();
            if (!MatchValidation.Succeeded(upload.Exit))
            {
                failure = $"fly ssh sftp put ended with {Describe(upload.Exit)}. {upload.StandardError.Trim()}".TrimEnd();
                continue;
            }

            var stage = await processes.CaptureAsync(SshCommand(machine, $"/opt/veloce/remote-job.sh stage {id} {number}"), ct);
            ct.ThrowIfCancellationRequested();
            if (MatchValidation.Succeeded(stage.Exit))
                return;

            failure = $"Remote job staging ended with {Describe(stage.Exit)}. {stage.StandardError.Trim()}".TrimEnd();
        }

        throw new RunnerException($"Cannot stage Fly run '{id}' on Machine '{machine.Id}'. {failure}");
    }

    private async Task<WorkerReceipt> RecoverAsync(RunId id, RunnerMachine machine, EvidenceFiles files, bool salvage,
        CancellationToken ct)
    {
        var (status, error) = await DownloadAsync(id, machine, files.Status, ct);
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
                        var (partial, _) = await DownloadAsync(id, machine, source, ct);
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
            var (partial, diagnostic) = await DownloadAsync(id, machine, destination, ct);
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

    private async Task<(string? Partial, string Diagnostic)> DownloadAsync(RunId id, RunnerMachine machine, string destination,
        CancellationToken ct)
    {
        var name = Path.GetFileName(destination);
        var remote = $"/work/{id}/{name}";
        var diagnostic = "";
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var partial = $"{destination}.partial.{Guid.NewGuid():N}";
            var download = await processes.CaptureAsync(SftpCommand(machine, "get", remote, partial), ct);
            ct.ThrowIfCancellationRequested();
            if (MatchValidation.Succeeded(download.Exit) && File.Exists(partial))
                return (partial, "");

            diagnostic = $"SFTP ended with {Describe(download.Exit)} without a complete file. {download.StandardError.Trim()}".TrimEnd();
        }

        return (null, $"Cannot recover '{name}' from Fly Machine '{machine.Id}'. {diagnostic}");
    }

    private ProcessStartInfo SshCommand(RunnerMachine machine, string command) =>
        FlyMachines.FlyCommand("ssh", "console", "--app", location.App.Name, "--machine", machine.Id, "--quiet", "-C", command);

    private ProcessStartInfo SftpCommand(RunnerMachine machine, string operation, string source, string destination) =>
        FlyMachines.FlyCommand("ssh", "sftp", operation, source, destination, "--app", location.App.Name, "--machine", machine.Id, "--quiet");

    private static string Describe(ChildExit exit) => exit.Canceled ? "cancellation"
        : exit.Code is { } code ? $"exit {code.ToString(CultureInfo.InvariantCulture)}" : exit.Signal ?? "unknown status";

    private static bool IsTransferFailure(Exception ex) => ex is RunnerException or OperationCanceledException or IOException or UnauthorizedAccessException;
}
