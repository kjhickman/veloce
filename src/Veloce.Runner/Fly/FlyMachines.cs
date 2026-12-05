using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.Fly;

internal sealed record FlyJobLocation(FlyApp App, FlyVm Vm, ImageDigest Image, int MaxSeconds, bool StaleImage = false);
internal sealed record ResolvedImage(ImageDigest Digest, bool IsStale);

internal sealed partial class FlyMachines(IChildProcesses processes, TimeProvider timeProvider) : IFlyAdmin, IFlyHostProvider
{
    private const string MachinePrefix = "veloce-run-";
    private const string Registry = "registry.fly.io/";
    private const string Dockerfile = "tools/runner/Dockerfile";
    private static readonly TimeSpan CleanupGrace = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SshTimeout = TimeSpan.FromMinutes(1);
    private static readonly JsonSerializerOptions FlyJson = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private static readonly JsonSerializerOptions ReceiptJson = new(FlyJson)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public Task<IExecutionHost> ResolveAsync(Target.Fly target, Repository repo, OpponentRoster? opponents, OpeningSnapshot book,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var resolved = ResolveImageWithStatus(repo, target.App, target.Image);
        var profile = new ExecutionProfile("linux-x64", target.Vm.VirtualCpus, $"fly:{target.Vm.Preset}:{target.Vm.Region}", resolved.Digest.Reference);
        return Task.FromResult<IExecutionHost>(new FlyHost(profile, new FlyJobLocation(target.App, target.Vm, resolved.Digest, target.MaxSeconds, resolved.IsStale),
            this, processes, timeProvider));
    }

    public async Task EnsureAppAsync(FlyApp app, CancellationToken ct)
    {
        if (await AppExistsAsync(app, ct))
            return;

        var result = await CaptureAsync(ct, "apps", "create", app.Name, "--org", app.Organization, "--yes", "--json");
        if (!MatchValidation.Succeeded(result.Exit) && !await AppExistsAsync(app, ct))
            throw Failure($"fly apps create '{app.Name}' in organization '{app.Organization}'", result.Exit, result.StandardError);
    }

    public async Task<ImageDigest> BuildImageAsync(Repository repo, FlyApp app, string tag, bool remote, Action<RunLine> onLine,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(tag) || tag[0] is '.' or '-' || !tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            throw new UsageException("Image tags must use ASCII letters, digits, '.', '_' or '-' and cannot start with '.' or '-'.");

        var sourceHash = ComputeImageSourceHash(repo);
        await EnsureAppAsync(app, ct);
        var image = remote ? await BuildRemoteAsync(repo, app, tag, onLine, ct) : await BuildLocalAsync(repo, app, tag, onLine, ct);
        var now = timeProvider.GetUtcNow();
        var nonce = Guid.NewGuid().ToString("N")[..8];
        var name = string.Create(CultureInfo.InvariantCulture, $"{now:yyyyMMddTHHmmssfffffff'Z'}-{nonce}.json");
        var directory = Directory.CreateDirectory(ImageDirectory(repo, app)).FullName;
        var path = Path.Combine(directory, name);
        var partial = path + ".partial";
        await using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
            await JsonSerializer.SerializeAsync(stream, new ImageReceipt(app.Organization, app.Name, tag, image.Reference, now, sourceHash), ReceiptJson, ct);

        ct.ThrowIfCancellationRequested();
        File.Move(partial, path);
        return image;
    }

    public static ImageDigest ResolveImage(Repository repo, FlyApp app, ImageDigest? requested) =>
        ResolveImageWithStatus(repo, app, requested).Digest;

    public static ResolvedImage ResolveImageWithStatus(Repository repo, FlyApp app, ImageDigest? requested)
    {
        if (requested is not null)
            return new ResolvedImage(NormalizeImageDigest(app, requested), false);

        var currentHash = ComputeImageSourceHash(repo);
        var directory = ImageDirectory(repo, app);
        if (Directory.Exists(directory))
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.json").OrderDescending(StringComparer.Ordinal))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var receipt = JsonSerializer.Deserialize<ImageReceipt>(stream, ReceiptJson);
                    if (receipt is not null && receipt.Organization == app.Organization && receipt.App == app.Name)
                    {
                        var digest = NormalizeImageDigest(app, new ImageDigest(receipt.Image));
                        var stale = currentHash is not null && receipt.SourceHash != currentHash;
                        return new ResolvedImage(digest, stale);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or UsageException)
                {
                }
            }
        }

        throw new UsageException($"No pinned image for Fly app '{app.Name}' in organization '{app.Organization}'. Run `fly build-image` or pass `--image`.");
    }

    internal static string? ComputeImageSourceHash(Repository repo)
    {
        var files = new List<string>();
        foreach (var single in new[] { "global.json", "data/openings/8moves_v3.pgn" })
        {
            var full = Path.Combine(repo.Root, single);
            if (File.Exists(full))
                files.Add(single);
        }

        foreach (var folder in new[] { "src/Veloce.Runner", "tools/runner" })
        {
            var full = Path.Combine(repo.Root, folder);
            if (!Directory.Exists(full))
                continue;

            foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(repo.Root, file).Replace(Path.DirectorySeparatorChar, '/');
                if (IsBuildOutput(relative))
                    continue;

                files.Add(relative);
            }
        }

        if (files.Count == 0)
            return null;

        files.Sort(StringComparer.Ordinal);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var separator = new byte[] { 0 };
        foreach (var relative in files)
        {
            hasher.AppendData(Encoding.UTF8.GetBytes(relative));
            hasher.AppendData(separator);
            hasher.AppendData(File.ReadAllBytes(Path.Combine(repo.Root, relative)));
            hasher.AppendData(separator);
        }

        return Convert.ToHexStringLower(hasher.GetHashAndReset());

        static bool IsBuildOutput(string relative) =>
            relative.Split('/').Any(segment => segment is "bin" or "obj");
    }

    public static ImageDigest NormalizeImageDigest(FlyApp app, ImageDigest digest)
    {
        if (digest.Reference.StartsWith('@'))
            return new ImageDigest($"{Registry}{app.Name}{digest.Reference}");
        if (!digest.Reference.StartsWith($"{Registry}{app.Name}@", StringComparison.Ordinal))
            throw new UsageException($"Fly image '{digest.Reference}' is not in the registry for app '{app.Name}'.");

        return digest;
    }

    public async Task<RunnerMachine> StartAsync(FlyJobLocation location, string uniqueName, CancellationToken ct,
        Action<RunLine>? onLine = null)
    {
        RequireOwnedName(uniqueName);
        var app = location.App;
        var image = NormalizeImageDigest(app, location.Image);
        var launch = await CaptureAsync(ct, "machine", "run", "--app", app.Name, "--name", uniqueName, "--region", location.Vm.Region,
            "--vm-size", location.Vm.Preset, "--detach", "--rm", "--restart", "no", image.Reference, "/bin/sleep",
            location.MaxSeconds.ToString(CultureInfo.InvariantCulture));
        var ids = LaunchIds().Matches(launch.StandardOutput).Select(match => match.Groups["id"].Value).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length > 1)
            throw new RunnerException($"Fly app '{app.Name}' returned multiple IDs for Machine '{uniqueName}'.");

        var reportedId = ids.SingleOrDefault();
        for (var retry = 0; ; retry++)
        {
            ListedMachine[] listed = [];
            try
            {
                listed = await ListMachinesAsync(app, ct);
            }
            catch (RunnerException) when (reportedId is null && retry < 3)
            {
            }

            if (FindOwned(app, uniqueName, listed) is { } machine)
            {
                if (reportedId is not null && machine.Id != reportedId)
                    throw new RunnerException($"Fly app '{app.Name}' lists Machine '{uniqueName}' as '{machine.Id}', but launch reported '{reportedId}'.");

                var otherOwned = listed.Count(item => item.Name != uniqueName
                    && TryParseOwnedMachine(item.Id, item.Name, item.State, item.Region) is not null);
                if (otherOwned > 0)
                    onLine?.Invoke(new RunLine($"Warning: {otherOwned} other runner Machine(s) are active in Fly app '{app.Name}'. Run 'just fly-status' to inspect.", true));

                return machine;
            }

            if (reportedId is not null || retry == 3)
                break;

            await Task.Delay(TimeSpan.FromSeconds(1 << retry), timeProvider, ct);
        }

        throw Failure($"fly machine run could not confirm Machine '{uniqueName}' (reported ID '{reportedId ?? "unknown"}') in app '{app.Name}'",
            launch.Exit, launch.StandardError);
    }

    public async Task WaitForSshAsync(FlyApp app, RunnerMachine machine, CancellationToken ct)
    {
        var wait = await CaptureAsync(ct, "machine", "wait", machine.Id, "--app", app.Name, "--state", "started", "--wait-timeout", "2m");
        if (!MatchValidation.Succeeded(wait.Exit))
            throw Failure($"fly machine wait for '{machine.Id}' in app '{app.Name}'", wait.Exit, wait.StandardError);

        using var timeout = new CancellationTokenSource(SshTimeout, timeProvider);
        using var probes = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var start = timeProvider.GetTimestamp();
        try
        {
            for (var interval = TimeSpan.FromSeconds(1); ; interval *= 2)
            {
                var test = await CaptureAsync(probes.Token, "ssh", "console", "--app", app.Name, "--machine", machine.Id, "--quiet", "-C", "/bin/true");
                if (MatchValidation.Succeeded(test.Exit))
                    return;

                var remaining = SshTimeout - timeProvider.GetElapsedTime(start);
                if (remaining <= TimeSpan.Zero)
                    break;

                await Task.Delay(interval < remaining ? interval : remaining, timeProvider, probes.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
        }

        ct.ThrowIfCancellationRequested();
        throw new RunnerException($"SSH did not become ready within 60 seconds for Machine '{machine.Id}' in app '{app.Name}'.");
    }

    public async Task DestroyOwnedAsync(FlyApp app, string uniqueName, RunnerMachine? machine, CancellationToken teardownCt)
    {
        try
        {
            RequireOwnedName(uniqueName);
            if (machine is not null && (machine.Name != uniqueName || !DomainSyntax.IsSlug(machine.Id)))
                throw new RunnerException("Machine ID or name does not match the owned Machine.");

            machine ??= FindOwned(app, uniqueName, await ListMachinesAsync(app, teardownCt));
            if (machine is null)
                return;

            var result = await CaptureAsync(teardownCt, "machine", "destroy", machine.Id, "--app", app.Name, "--force");
            if (MatchValidation.Succeeded(result.Exit))
                return;

            if (!(await ListMachinesAsync(app, teardownCt)).Any(item => item.Id == machine.Id || item.Name == uniqueName))
                return;

            throw Failure("fly machine destroy", result.Exit, result.StandardError);
        }
        catch (Exception ex) when (ex is RunnerException or OperationCanceledException)
        {
            var nextStep = machine?.Id is { } id
                ? $"Run 'just fly-cleanup --machine {id}' to remove it."
                : "Run 'just fly-status' and 'just fly-cleanup --all' to inspect and remove it.";
            throw new RunnerException($"Could not confirm destruction in Fly app '{app.Name}' for Machine '{uniqueName}' (ID '{machine?.Id ?? "unknown"}'). {nextStep} {ex.Message}", ex);
        }
    }

    public async Task<IReadOnlyList<RunnerMachine>> StatusAsync(FlyApp app, CancellationToken ct)
    {
        if (!await AppExistsAsync(app, ct))
            throw new RunnerException($"Fly app '{app.Name}' was not found in organization '{app.Organization}'.");

        return (await ListMachinesAsync(app, ct)).Select(machine => TryParseOwnedMachine(machine.Id, machine.Name, machine.State, machine.Region))
            .OfType<RunnerMachine>().OrderBy(machine => machine.Deadline).ToArray();
    }

    public async Task<IReadOnlyList<RunnerMachine>> CleanupAsync(FlyApp app, string? machineId, bool all, bool dryRun, CancellationToken ct)
    {
        if (all && machineId is not null)
            throw new UsageException("--all cannot be combined with --machine.");

        var owned = await StatusAsync(app, ct);
        var now = timeProvider.GetUtcNow();
        RunnerMachine[] selected = all
            ? [.. owned]
            : machineId is null
                ? [.. owned.Where(machine => now - machine.Deadline >= CleanupGrace)]
                : [owned.FirstOrDefault(machine => machine.Id == machineId)
                    ?? throw new RunnerException($"Machine '{machineId}' was not found or is not runner-owned in Fly app '{app.Name}'.")];

        if (!dryRun)
            foreach (var machine in selected)
                await DestroyOwnedAsync(app, machine.Name, machine, ct);

        return selected;
    }

    public static string FormatOwnedMachineName(DateTimeOffset deadline, RunId id) =>
        string.Create(CultureInfo.InvariantCulture, $"{MachinePrefix}{deadline.ToUnixTimeSeconds()}-{id.Value}");

    public static RunnerMachine? TryParseOwnedMachine(string id, string name, string state, string region) =>
        ParseDeadline(name) is { } deadline && DomainSyntax.IsSlug(id) ? new RunnerMachine(id, name, state, region, deadline) : null;

    internal static ProcessStartInfo FlyCommand(params string[] args)
    {
        var start = Command("fly", args);
        start.Environment["FLY_NO_PROMPT"] = "1";
        return start;
    }

    private async Task<ImageDigest> BuildLocalAsync(Repository repo, FlyApp app, string tag, Action<RunLine> onLine, CancellationToken ct)
    {
        await AuthorizeDockerAsync(ct);
        var scratch = Directory.CreateTempSubdirectory("veloce-image-");
        try
        {
            var metadata = Path.Combine(scratch.FullName, "metadata.json");
            var start = Command("docker", "buildx", "build", "--platform", "linux/amd64", "--tag", $"{Registry}{app.Name}:{tag}",
                "--push", "--provenance=false", "--sbom=false", "--metadata-file", metadata, "-f", Dockerfile, repo.Root);
            start.WorkingDirectory = repo.Root;
            await StreamBuildAsync(start, "docker buildx build", onLine, ct);

            try
            {
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(metadata, ct));
                return PinImage(app, document.RootElement.GetProperty("containerimage.digest").GetString());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                or KeyNotFoundException or UsageException)
            {
                throw new RunnerException($"Cannot read image digest from docker buildx build metadata: {ex.Message}", ex);
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private async Task<ImageDigest> BuildRemoteAsync(Repository repo, FlyApp app, string tag, Action<RunLine> onLine, CancellationToken ct)
    {
        var repository = $"{Registry}{app.Name}";
        var tagged = $"{repository}:{tag}";
        var found = new HashSet<string>(StringComparer.Ordinal);
        var deploy = FlyCommand("deploy", "--app", app.Name, "--remote-only", "--build-only", "--push", "--dockerfile", Dockerfile,
            "--image-label", tag);
        deploy.WorkingDirectory = repo.Root;
        await StreamBuildAsync(deploy, "fly deploy", line =>
        {
            foreach (Match match in ImageRefs().Matches(line.Text))
            {
                var prefix = match.Groups["reference"].Value;
                if (prefix.Length == 0 || prefix == repository || prefix == tagged)
                    found.Add(match.Groups["digest"].Value);
            }

            onLine(line);
        }, ct);
        if (found.Count == 1)
            return PinImage(app, found.Single());

        await AuthorizeDockerAsync(ct);
        const string stage = "docker buildx imagetools inspect";
        CapturedChild inspect;
        try
        {
            inspect = await processes.CaptureAsync(Command("docker", "buildx", "imagetools", "inspect", "--format", "{{json .Manifest.Digest}}", tagged), ct);
        }
        catch (RunnerException ex)
        {
            throw new RunnerException($"{stage} failed for '{tagged}': {ex.Message}", ex);
        }

        ct.ThrowIfCancellationRequested();
        if (!MatchValidation.Succeeded(inspect.Exit))
            throw Failure(stage, inspect.Exit, inspect.StandardError);

        try
        {
            return PinImage(app, JsonSerializer.Deserialize<string>(inspect.StandardOutput));
        }
        catch (Exception ex) when (ex is JsonException or UsageException)
        {
            throw new RunnerException($"Cannot read an image digest for '{tagged}' from {stage}: {ex.Message}", ex);
        }
    }

    private async Task AuthorizeDockerAsync(CancellationToken ct)
    {
        var result = await CaptureAsync(ct, "auth", "docker");
        if (!MatchValidation.Succeeded(result.Exit))
            throw Failure("fly auth docker", result.Exit, result.StandardError);
    }

    private async Task StreamBuildAsync(ProcessStartInfo start, string stage, Action<RunLine> onLine, CancellationToken ct)
    {
        ChildExit exit;
        try
        {
            exit = await processes.StreamAsync(start, onLine, ct);
        }
        catch (RunnerException ex)
        {
            throw new RunnerException($"{stage} failed: {ex.Message}", ex);
        }

        ct.ThrowIfCancellationRequested();
        if (!MatchValidation.Succeeded(exit))
            throw Failure(stage, exit, "");
    }

    private async Task<bool> AppExistsAsync(FlyApp app, CancellationToken ct) =>
        (await ReadListAsync<ListedApp>(ct, "apps", "list", "--org", app.Organization, "--json"))
            .Any(item => item.Name == app.Name && item.Organization.Slug == app.Organization);

    private Task<ListedMachine[]> ListMachinesAsync(FlyApp app, CancellationToken ct) =>
        ReadListAsync<ListedMachine>(ct, "machine", "list", "--app", app.Name, "--json");

    private static RunnerMachine? FindOwned(FlyApp app, string name, ListedMachine[] machines)
    {
        var matches = machines.Where(machine => machine.Name == name).ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => TryParseOwnedMachine(matches[0].Id, name, matches[0].State, matches[0].Region)
                ?? throw new RunnerException($"Invalid ID for Fly Machine '{name}' in app '{app.Name}'."),
            _ => throw new RunnerException($"Fly app '{app.Name}' has multiple Machines named '{name}'.")
        };
    }

    private async Task<T[]> ReadListAsync<T>(CancellationToken ct, params string[] args) where T : class
    {
        var result = await CaptureAsync(ct, args);
        var stage = $"fly {args[0]} {args[1]}";
        if (!MatchValidation.Succeeded(result.Exit))
            throw Failure(stage, result.Exit, result.StandardError);

        try
        {
            var entries = JsonSerializer.Deserialize<T[]>(result.StandardOutput, FlyJson);
            if (entries is null || entries.Any(entry => entry is null))
                throw new JsonException("Expected a list of objects.");

            return entries;
        }
        catch (JsonException ex)
        {
            throw new RunnerException($"Invalid JSON from {stage}: {ex.Message}", ex);
        }
    }

    private async Task<CapturedChild> CaptureAsync(CancellationToken ct, params string[] args)
    {
        CapturedChild result;
        try
        {
            result = await processes.CaptureAsync(FlyCommand(args), ct);
        }
        catch (RunnerException ex)
        {
            throw new RunnerException($"fly {args[0]} {args[1]} failed: {ex.Message}", ex);
        }

        ct.ThrowIfCancellationRequested();
        return result;
    }

    private static ProcessStartInfo Command(string executable, params string[] args)
    {
        var start = new ProcessStartInfo(executable);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        return start;
    }

    private static ImageDigest PinImage(FlyApp app, string? digest) =>
        NormalizeImageDigest(app, new ImageDigest(digest is not null && digest.StartsWith('@') ? digest : $"@{digest}"));

    private static string ImageDirectory(Repository repo, FlyApp app) =>
        Path.Combine(repo.Root, "artifacts", "runner", "images", app.Organization, app.Name);

    private static RunnerException Failure(string stage, ChildExit exit, string error) =>
        new($"{stage} failed (exit {exit.Code?.ToString(CultureInfo.InvariantCulture) ?? exit.Signal ?? "unknown"}). {error.Trim()}".TrimEnd());

    private static void RequireOwnedName(string name)
    {
        if (ParseDeadline(name) is null)
            throw new RunnerException($"Fly Machine name '{name}' is not runner-owned.");
    }

    private static DateTimeOffset? ParseDeadline(string name)
    {
        if (!name.StartsWith(MachinePrefix, StringComparison.Ordinal))
            return null;

        var remainder = name.AsSpan(MachinePrefix.Length);
        var separator = remainder.IndexOf('-');
        if (separator <= 0 || (separator > 1 && remainder[0] == '0')
            || !long.TryParse(remainder[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return null;

        try
        {
            _ = RunId.Parse(remainder[(separator + 1)..].ToString());
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (Exception ex) when (ex is UsageException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^[ \t]*Machine ID:[ \t]+(?<id>[a-z0-9][a-z0-9-]*)[ \t\r]*$", RegexOptions.Multiline)]
    private static partial Regex LaunchIds();

    [GeneratedRegex(@"(?<reference>[a-zA-Z0-9._:/-]*)(?<digest>@sha256:[0-9a-f]{64})(?![a-zA-Z0-9])")]
    private static partial Regex ImageRefs();

    private sealed record ImageReceipt(string Organization, string App, string Tag, string Image, DateTimeOffset CreatedAt, string? SourceHash = null);
    private sealed record ListedApp(string Name, ListedOrganization Organization);
    private sealed record ListedOrganization(string Slug);
    private sealed record ListedMachine([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("state")] string State, [property: JsonPropertyName("region")] string Region);
}
