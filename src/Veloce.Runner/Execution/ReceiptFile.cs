using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Veloce.Runner.Domain;

namespace Veloce.Runner.Execution;

internal static class ReceiptFile
{
    public const int ProtocolVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static async Task WriteAsync(EvidenceFiles files, WorkerReceipt receipt, CancellationToken ct)
    {
        var partial = files.Status + ".partial";
        await using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
            await JsonSerializer.SerializeAsync(stream, receipt, JsonOptions, ct);

        ct.ThrowIfCancellationRequested();
        File.Move(partial, files.Status);
    }

    public static Task<WorkerReceipt> ReadAsync(EvidenceFiles files, RunId id, CancellationToken ct) =>
        ReadAsync(files.Status, files, id, ct);

    internal static async Task<WorkerReceipt> ReadAsync(string path, EvidenceFiles files, RunId id, CancellationToken ct)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            var receipt = await JsonSerializer.DeserializeAsync<WorkerReceipt>(stream, JsonOptions, ct)
                ?? throw new RunnerException("Worker receipt is empty.");
            Validate(receipt, id);
            ResolveArtifacts(new ExecutionEvidence(files, receipt));
            return receipt;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new RunnerException($"Cannot read worker receipt '{path}': {ex.Message}", ex);
        }
    }

    internal static void Validate(WorkerReceipt receipt, RunId id)
    {
        if (receipt.ProtocolVersion != ProtocolVersion)
            throw new RunnerException($"Unsupported worker receipt protocol version {receipt.ProtocolVersion}.");
        if (receipt.RunId != id.Value)
            throw new RunnerException($"Worker receipt does not match run '{id}'.");
        if (!Enum.IsDefined(receipt.Stop) || receipt.Stages.IsDefault || receipt.Artifacts.IsDefault
            || receipt.Stages.Any(stage => stage is null || stage.Exit is null || !Enum.IsDefined(stage.Stage)))
            throw new RunnerException("Worker receipt has invalid stages, artifacts or terminal state.");
    }

    public static async Task VerifyArtifactsAsync(ExecutionEvidence evidence, CancellationToken ct)
    {
        foreach (var (digest, path) in ResolveArtifacts(evidence))
            await VerifyArtifactAsync(digest, path, ct);
    }

    internal static async Task VerifyArtifactAsync(ArtifactDigest digest, string path, CancellationToken ct)
    {
        var actual = await MeasureAsync(path, ct);
        if (actual.Bytes != digest.Bytes || actual.Sha256 != digest.Sha256)
            throw new RunnerException($"Worker artifact '{digest.Name}' does not match its receipt.");
    }

    internal static List<(ArtifactDigest Digest, string Path)> ResolveArtifacts(ExecutionEvidence evidence)
    {
        if (evidence.Receipt.Artifacts.IsDefault)
            throw new RunnerException("Worker receipt does not declare its artifacts.");

        var allowed = ArtifactPaths(evidence.Files).ToDictionary(path => Path.GetFileName(path), StringComparer.Ordinal);
        var artifacts = new List<(ArtifactDigest, string)>();
        foreach (var digest in evidence.Receipt.Artifacts)
        {
            if (digest is null || digest.Name is null || !allowed.Remove(digest.Name, out var path)
                || digest.Bytes < 0 || !DomainSyntax.IsLowerHex(digest.Sha256, 64))
                throw new RunnerException("Worker receipt has an invalid or duplicate artifact digest.");

            artifacts.Add((digest, path));
        }

        return artifacts;
    }

    internal static async Task<ImmutableArray<ArtifactDigest>> HashArtifactsAsync(EvidenceFiles files, CancellationToken ct)
    {
        var artifacts = ImmutableArray.CreateBuilder<ArtifactDigest>();
        foreach (var path in ArtifactPaths(files))
            if (File.Exists(path))
                artifacts.Add(await MeasureAsync(path, ct));

        return artifacts.ToImmutable();
    }

    private static string[] ArtifactPaths(EvidenceFiles files) =>
        [files.Pgn, files.Events, files.FastchessLog, files.Anchors, files.RatingsCsv, files.RatingsText, files.Config];

    private static async Task<ArtifactDigest> MeasureAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            return new ArtifactDigest(Path.GetFileName(path), stream.Length,
                Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RunnerException($"Cannot hash worker artifact '{path}': {ex.Message}", ex);
        }
    }
}
