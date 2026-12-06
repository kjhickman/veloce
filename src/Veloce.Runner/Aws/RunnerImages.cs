using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Aws;

internal sealed record PinnedImage(AmiId Image, bool IsStale);

internal sealed class RunnerImages(AwsCli aws, Ec2Leases leases, IChildProcesses processes, TimeProvider timeProvider)
{
    private const string Dockerfile = "tools/runner/Dockerfile";
    private const string UbuntuParameter = "/aws/service/canonical/ubuntu/server/24.04/stable/current/amd64/hvm/ebs-gp3/ami-id";
    private const string PayloadPath = "/tmp/veloce-payload.tar.gz";
    private static readonly LeaseLifetime BuilderLifetime = LeaseLifetime.FromSeconds(2_700);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions ReceiptJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true
    };

    public async Task<AmiId> BuildAsync(Repository repo, SshCidr? cidr, Action<RunLine> onLine, CancellationToken ct)
    {
        var sourceHash = ComputeSourceHash(repo) ?? throw new RunnerException("No runner image inputs found.");
        var scratch = Directory.CreateTempSubdirectory("veloce-ami-");
        try
        {
            var payload = await BuildPayloadAsync(repo, scratch.FullName, onLine, ct);
            if (ComputeSourceHash(repo) != sourceHash)
                throw new RunnerException("Runner image inputs changed during the Docker build. Retry 'just aws-build-image'.");

            var baseImage = await aws.RequireAsync("Resolving the Ubuntu 24.04 base AMI", ct, "ssm", "get-parameter", "--name", UbuntuParameter);
            var baseId = AmiId.Parse(baseImage.GetProperty("Parameter").GetProperty("Value").GetString()!);
            var request = new LeaseRequest(LeaseKind.Build, RunId.New(), Ec2InstanceType.Builder, baseId, BuilderLifetime, cidr);
            var name = $"veloce-runner-{request.Id}";
            var ami = await leases.WithInstanceAsync(request, async (builder, leaseCt) =>
            {
                var remaining = builder.Lease.AttachDeadline - timeProvider.GetUtcNow();
                if (remaining <= TimeSpan.Zero)
                    throw new RunnerException($"AMI bake '{name}' exceeded the builder lease deadline.");

                using var limit = new CancellationTokenSource(remaining, timeProvider);
                using var build = CancellationTokenSource.CreateLinkedTokenSource(leaseCt, limit.Token);
                try
                {
                    await BakeAsync(builder.Ssh, payload, onLine, build.Token);
                    await StopBuilderAsync(builder.Id, build.Token);
                    return await CaptureImageAsync(builder.Id, name, sourceHash, build.Token);
                }
                catch (OperationCanceledException ex) when (limit.IsCancellationRequested && !leaseCt.IsCancellationRequested)
                {
                    throw new RunnerException($"AMI bake '{name}' exceeded the builder lease deadline.", ex);
                }
            }, onLine, ct);

            ct.ThrowIfCancellationRequested();
            var createdAt = timeProvider.GetUtcNow();
            var receipt = new ImageReceipt(AwsCli.Region, ami.Value, baseId.Value, createdAt, sourceHash);
            var directory = Directory.CreateDirectory(ReceiptDirectory(repo)).FullName;
            var path = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"{createdAt:yyyyMMdd-HHmmss.fffffff}-{request.Id}.json"));
            var partial = path + ".partial";
            try
            {
                await File.WriteAllTextAsync(partial, JsonSerializer.Serialize(receipt, ReceiptJson), ct);
                ct.ThrowIfCancellationRequested();
                File.Move(partial, path);
            }
            finally
            {
                File.Delete(partial);
            }

            return ami;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    public static PinnedImage Resolve(Repository repo, AmiId? requested)
    {
        if (requested is not null)
            return new PinnedImage(requested, false);

        var directory = ReceiptDirectory(repo);
        if (Directory.Exists(directory))
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.json").OrderDescending(StringComparer.Ordinal))
            {
                try
                {
                    var receipt = JsonSerializer.Deserialize<ImageReceipt>(File.ReadAllText(path), ReceiptJson);
                    if (receipt is not null && receipt.Region == AwsCli.Region && DomainSyntax.IsEc2Id(receipt.Image, "ami-"))
                        return new PinnedImage(AmiId.Parse(receipt.Image), receipt.SourceHash != ComputeSourceHash(repo));
                }
                catch (JsonException)
                {
                }
            }
        }

        throw new UsageException($"No pinned runner AMI in {AwsCli.Region}. Run 'just aws-build-image' or pass --ami.");
    }

    internal static string? ComputeSourceHash(Repository repo)
    {
        var files = new List<string>();
        foreach (var path in new[] { "global.json", "data/openings/8moves_v3.pgn" })
            if (File.Exists(Path.Combine(repo.Root, path)))
                files.Add(path);

        foreach (var folder in new[] { "src/Veloce.Runner", "tools/runner" })
        {
            var full = Path.Combine(repo.Root, folder);
            if (!Directory.Exists(full))
                continue;

            foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(repo.Root, file).Replace(Path.DirectorySeparatorChar, '/');
                if (!relative.Split('/').Any(part => part is "bin" or "obj")
                    && !relative.StartsWith("src/Veloce.Runner/Aws/", StringComparison.Ordinal)
                    && relative is not ("src/Veloce.Runner/Commands/AwsCommands.cs" or "src/Veloce.Runner/Domain/AwsTypes.cs"))
                    files.Add(relative);
            }
        }

        if (files.Count == 0)
            return null;

        files.Sort(StringComparer.Ordinal);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] separator = [0];
        foreach (var path in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(path));
            hash.AppendData(separator);
            hash.AppendData(File.ReadAllBytes(Path.Combine(repo.Root, path)));
            hash.AppendData(separator);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private async Task<string> BuildPayloadAsync(Repository repo, string directory, Action<RunLine> onLine, CancellationToken ct)
    {
        var tar = Path.Combine(directory, "payload.tar");
        var start = new ProcessStartInfo("docker", ["buildx", "build", "--platform", "linux/amd64", "--target", "payload",
            "--output", $"type=tar,dest={tar}", "-f", Dockerfile, "."]) { WorkingDirectory = repo.Root };
        var exit = await processes.StreamAsync(start, onLine, ct);
        ct.ThrowIfCancellationRequested();
        if (!MatchValidation.Succeeded(exit) || !File.Exists(tar))
            throw new RunnerException("Docker Buildx did not export the runner payload.");

        var gzip = tar + ".gz";
        await using var source = File.OpenRead(tar);
        await using var file = File.Create(gzip);
        await using var compression = new GZipStream(file, CompressionLevel.Optimal);
        await source.CopyToAsync(compression, ct);
        return gzip;
    }

    private async Task BakeAsync(SshEndpoint ssh, string payload, Action<RunLine> onLine, CancellationToken ct)
    {
        CapturedChild upload;
        var attempt = 0;
        do
        {
            upload = await processes.CaptureAsync(ssh.Upload(payload, PayloadPath), ct);
            ct.ThrowIfCancellationRequested();
        } while (!MatchValidation.Succeeded(upload.Exit) && ++attempt < 2);

        if (!MatchValidation.Succeeded(upload.Exit))
            throw new RunnerException($"Cannot upload the runner payload to the AMI builder. {upload.StandardError.Trim()}".TrimEnd());

        var command = $"sudo -n tar --no-overwrite-dir -xzf {PayloadPath} -C / && sudo -n {RemoteLayout.ImageRoot}/bake-ami.sh";
        var exit = await processes.StreamAsync(ssh.Run(command), onLine, ct);
        ct.ThrowIfCancellationRequested();
        if (!MatchValidation.Succeeded(exit))
            throw new RunnerException("bake-ami.sh did not finish successfully on the AMI builder.");
    }

    private async Task StopBuilderAsync(InstanceId id, CancellationToken ct)
    {
        var stopped = await aws.CallAsync(ct, "ec2", "stop-instances", "--instance-ids", id.Value);
        if (stopped is AwsReply.Rejected)
            throw new RunnerException($"EC2 rejected stopping the AMI builder {id}. {stopped.Describe()}");

        var until = timeProvider.GetUtcNow() + StopTimeout;
        do
        {
            var state = await aws.CallAsync(ct, "ec2", "describe-instances", "--instance-ids", id.Value);
            if (state is AwsReply.Ok ok && ok.Body.TryGetProperty("Reservations", out var reservations)
                && reservations.GetArrayLength() == 1 && reservations[0].GetProperty("Instances") is var instances && instances.GetArrayLength() == 1)
            {
                var name = instances[0].GetProperty("State").GetProperty("Name").GetString();
                if (name == "stopped")
                    return;
                if (name is "terminated" or "shutting-down")
                    throw new RunnerException($"AMI builder {id} entered {name} before EC2 could capture the image.");
            }
            else if (state is AwsReply.Rejected)
            {
                throw new RunnerException($"Cannot check whether AMI builder {id} stopped. {state.Describe()}");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), timeProvider, ct);
        } while (timeProvider.GetUtcNow() < until);

        throw new RunnerException($"EC2 did not confirm that AMI builder {id} stopped. {stopped.Describe()}");
    }

    private async Task<AmiId> CaptureImageAsync(InstanceId id, string name, string sourceHash, CancellationToken ct)
    {
        var tags = JsonSerializer.Serialize(new[] { "image", "snapshot" }.Select(type => new
        {
            ResourceType = type,
            Tags = new[] { new { Key = "Name", Value = name }, new { Key = Ec2Lease.ManagedTag, Value = "true" },
                new { Key = "veloce:source-hash", Value = sourceHash } }
        }));
        var reply = await aws.CallAsync(ct, "ec2", "create-image", "--instance-id", id.Value, "--name", name,
            "--description", $"Veloce runner {sourceHash[..12]}", "--tag-specifications", tags);
        if (reply is AwsReply.Rejected)
            throw new RunnerException($"EC2 rejected the runner AMI bake '{name}'. {reply.Describe()}");

        string? imageId = reply is AwsReply.Ok ok && ok.Body.TryGetProperty("ImageId", out var image) ? image.GetString() : null;
        while (true)
        {
            var lookup = imageId is null ? new[] { "--owners", "self", "--filters", $"Name=name,Values={name}" } : ["--image-ids", imageId];
            var listed = await aws.CallAsync(ct, ["ec2", "describe-images", .. lookup]);
            if (listed is AwsReply.Ok found && found.Body.TryGetProperty("Images", out var images) && images.GetArrayLength() == 1)
            {
                var entry = images[0];
                imageId = entry.GetProperty("ImageId").GetString();
                switch (entry.GetProperty("State").GetString())
                {
                    case "available":
                        if (entry.GetProperty("RootDeviceName").GetString() != Ec2Leases.RootDevice || entry.GetProperty("Architecture").GetString() != "x86_64")
                            throw new RunnerException($"Runner AMI {imageId} must have root device {Ec2Leases.RootDevice} and architecture x86_64.");
                        return AmiId.Parse(imageId!);
                    case "pending":
                        break;
                    default:
                        throw new RunnerException($"EC2 AMI '{name}' did not become available. {entry}");
                }
            }
            else if (listed is AwsReply.Rejected { Code: not "InvalidAMIID.NotFound" })
            {
                throw new RunnerException($"Cannot verify the runner AMI '{name}'. {listed.Describe()}");
            }

            await Task.Delay(TimeSpan.FromSeconds(5), timeProvider, ct);
        }
    }

    private static string ReceiptDirectory(Repository repo) => Path.Combine(repo.Root, "artifacts", "runner", "images", "aws", AwsCli.Region);

    private sealed record ImageReceipt(string Region, string Image, string BaseImage, DateTimeOffset CreatedAt, string SourceHash);
}
