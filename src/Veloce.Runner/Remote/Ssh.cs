using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;

namespace Veloce.Runner.Remote;

internal sealed class SshIdentity : IDisposable
{
    public const string HostAlias = "veloce-runner-host";

    private readonly DirectoryInfo scratch;

    private SshIdentity(DirectoryInfo scratch, string clientPublicKey, string hostPrivateKey, string hostPublicKey)
    {
        this.scratch = scratch;
        ClientPublicKey = clientPublicKey;
        HostPrivateKey = hostPrivateKey;
        HostPublicKey = hostPublicKey;
    }

    public string Directory => scratch.FullName;
    public string ClientPublicKey { get; }
    public string HostPrivateKey { get; }
    public string HostPublicKey { get; }

    public static async Task<SshIdentity> CreateAsync(IChildProcesses processes, CancellationToken ct)
    {
        var scratch = System.IO.Directory.CreateTempSubdirectory("veloce-ssh-");
        try
        {
            await GenerateAsync("client");
            await GenerateAsync("host");
            var clientPublic = (await File.ReadAllTextAsync(Path.Combine(scratch.FullName, "client.pub"), ct)).Trim();
            var hostPublic = (await File.ReadAllTextAsync(Path.Combine(scratch.FullName, "host.pub"), ct)).Trim();
            var hostPrivate = await File.ReadAllTextAsync(Path.Combine(scratch.FullName, "host"), ct);
            await File.WriteAllTextAsync(Path.Combine(scratch.FullName, "known_hosts"), $"{HostAlias} {hostPublic}\n", ct);
            return new SshIdentity(scratch, clientPublic, hostPrivate, hostPublic);
        }
        catch
        {
            scratch.Delete(recursive: true);
            throw;
        }

        async Task GenerateAsync(string key)
        {
            var start = new ProcessStartInfo("ssh-keygen", ["-q", "-t", "ed25519", "-N", "", "-C", $"veloce-{key}", "-f", Path.Combine(scratch.FullName, key)]);
            var result = await processes.CaptureAsync(start, ct);
            ct.ThrowIfCancellationRequested();
            if (!MatchValidation.Succeeded(result.Exit))
                throw new RunnerException($"Cannot generate SSH {key} key. {result.StandardError.Trim()}".TrimEnd());
        }
    }

    public SshEndpoint At(string address) => new(address, Path.Combine(Directory, "client"), Path.Combine(Directory, "known_hosts"));

    public void Dispose()
    {
        if (scratch.Exists)
            scratch.Delete(recursive: true);
    }
}

internal sealed class SshEndpoint
{
    private readonly string identityFile;
    private readonly string knownHostsFile;

    internal SshEndpoint(string address, string identityFile, string knownHostsFile)
    {
        if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != address)
            throw new RunnerException($"Invalid SSH endpoint IPv4 address '{address}'.");

        Address = address;
        this.identityFile = identityFile;
        this.knownHostsFile = knownHostsFile;
    }

    public string Address { get; }

    public ProcessStartInfo Run(string remoteCommand) => Command("ssh", "-T", Destination, remoteCommand);

    public ProcessStartInfo Upload(string localPath, string remotePath) => Command("scp", "--", localPath, $"{Destination}:{remotePath}");

    public ProcessStartInfo Download(string remotePath, string localPath) => Command("scp", "--", $"{Destination}:{remotePath}", localPath);

    private string Destination => $"{RemoteLayout.User}@{Address}";

    private ProcessStartInfo Command(string tool, params string[] args) => new(tool,
    [
        "-F", "none", "-i", identityFile,
        "-o", "IdentitiesOnly=yes", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
        "-o", "GlobalKnownHostsFile=none", "-o", $"UserKnownHostsFile=\"{knownHostsFile}\"", "-o", $"HostKeyAlias={SshIdentity.HostAlias}",
        "-o", "HostKeyAlgorithms=ssh-ed25519", "-o", "ConnectTimeout=10", "-o", "ServerAliveInterval=15",
        "-o", "ServerAliveCountMax=8", "-o", "LogLevel=ERROR", .. args
    ]);
}
