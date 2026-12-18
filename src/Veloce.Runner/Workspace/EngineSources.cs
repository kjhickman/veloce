using System.Collections.Immutable;
using System.Diagnostics;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;

namespace Veloce.Runner.Workspace;

internal sealed record Repository(string Root, string MainRoot);
internal sealed record EngineSnapshot(string Root, string ProvenanceCommit, string TreeHash);
internal sealed record SourceSnapshots(EngineSnapshot Candidate, EngineSnapshot? Baseline);
internal enum EngineBuild { Standard, Tuning }

internal sealed class EngineSources(IChildProcesses processes)
{
    private static readonly string[] EnginePaths =
    [
        "global.json", "Directory.Build.props", "Directory.Build.targets",
        "Directory.Packages.props", "NuGet.config", "src/Veloce", "src/Veloce.Uci"
    ];
    private static readonly string[] GitLocationVariables =
        ["GIT_DIR", "GIT_COMMON_DIR", "GIT_WORK_TREE", "GIT_IMPLICIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY",
            "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_QUARANTINE_PATH", "GIT_PREFIX", "GIT_SHALLOW_FILE"];

    public async Task<Repository> FindRepositoryAsync(string startDirectory, CancellationToken ct)
    {
        var root = (await ReadGitAsync(startDirectory, ct, "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n');
        if (!File.Exists(Path.Combine(root, "Veloce.slnx")))
            throw new RunnerException($"No Veloce.slnx found in Git worktree '{root}'.");

        var commonDir = (await ReadGitAsync(root, ct, "rev-parse", "--path-format=absolute", "--git-common-dir")).TrimEnd('\r', '\n');
        return new Repository(root, Path.GetDirectoryName(commonDir)!);
    }

    public async Task<SourceSnapshots> CaptureAsync(Repository repo, SourcePolicy source, bool withBaseline, string scratchRoot, CancellationToken ct)
    {
        var head = (await ReadGitAsync(repo.Root, ct, "rev-parse", "--verify", "HEAD^{commit}")).Trim();
        string? baselineCommit = null;
        if (withBaseline)
        {
            var baseline = await processes.CaptureAsync(Git(repo.Root, "rev-parse", "--verify", "refs/heads/baseline^{commit}"), ct);
            ct.ThrowIfCancellationRequested();
            if (!Succeeded(baseline.Exit))
                throw new RunnerException("No baseline commit found at refs/heads/baseline.");

            baselineCommit = baseline.StandardOutput.Trim();
        }

        var candidateRoot = Path.Combine(scratchRoot, "candidate");
        Directory.CreateDirectory(candidateRoot);
        HashSet<string> candidateExecutablePaths;
        if (source == SourcePolicy.Clean)
        {
            var status = await ReadGitAsync(repo.Root, ct, "status", "--porcelain", "--untracked-files=normal");
            if (status.Length > 0)
                throw new RunnerException("The Veloce worktree has changes. Commit them or use --dirty.");

            candidateExecutablePaths = await ArchiveAsync(repo, head, scratchRoot, candidateRoot, ct);
        }
        else
        {
            candidateExecutablePaths = await CopyDirtyAsync(repo, candidateRoot, ct);
        }

        var gitdb = Path.Combine(scratchRoot, "gitdb");
        Directory.CreateDirectory(Path.Combine(gitdb, "objects"));
        var candidate = new EngineSnapshot(candidateRoot, head, await HashTreeAsync(repo, candidateRoot, gitdb, candidateExecutablePaths, ct));

        EngineSnapshot? baselineSnapshot = null;
        if (baselineCommit is not null)
        {
            var baselineRoot = Path.Combine(scratchRoot, "baseline");
            Directory.CreateDirectory(baselineRoot);
            var baselineExecutablePaths = await ArchiveAsync(repo, baselineCommit, scratchRoot, baselineRoot, ct);
            baselineSnapshot = new EngineSnapshot(baselineRoot, baselineCommit, await HashTreeAsync(repo, baselineRoot, gitdb, baselineExecutablePaths, ct));
        }

        return new SourceSnapshots(candidate, baselineSnapshot);
    }

    public async Task<bool> HasUncommittedEngineInputsAsync(Repository repo, CancellationToken ct) =>
        (await ReadGitAsync(repo.Root, ct, ["status", "--porcelain", "--untracked-files=normal", "--", .. EnginePaths])).Length > 0;

    public async Task<ImmutableArray<string>> EngineCommitsAsync(Repository repo, string from, string to, CancellationToken ct)
    {
        var log = await ReadGitAsync(repo.Root, ct,
            ["log", "--no-show-signature", "--no-color", "-z", "--format=%h %s", $"{from}..{to}", "--", .. EnginePaths]);
        return [.. log.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(commit => string.Concat(commit.Select(c => char.IsControl(c) ? ' ' : c)))];
    }

    public async Task<string> PublishAsync(SourceSnapshots source, EngineBuild build, string engineRid, string scratchRoot,
        Action<RunLine> onLine, CancellationToken ct)
    {
        var engines = Path.Combine(scratchRoot, "engines");
        await PublishEngineAsync(source.Candidate, "candidate");
        if (source.Baseline is { } baseline)
            await PublishEngineAsync(baseline, "baseline");

        return engines;

        async Task PublishEngineAsync(EngineSnapshot engine, string kind)
        {
            var output = Path.Combine(engines, kind);
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = engine.Root };
            string[] arguments = ["publish", "src/Veloce.Uci/Veloce.Uci.csproj", "--configuration", "Release",
                "--runtime", engineRid, "--self-contained", "true", "--artifacts-path", Path.Combine(scratchRoot, "build", kind),
                "--output", output, $"-p:MinVerVersionOverride=0.0.0-runner.g{engine.TreeHash[..12]}",
                .. build == EngineBuild.Tuning ? ["-p:VeloceTune=true"] : Array.Empty<string>()];
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);

            var exit = await processes.StreamAsync(start, onLine, ct);
            ct.ThrowIfCancellationRequested();
            if (!Succeeded(exit))
                throw new RunnerException($"Publishing {kind} for {engineRid} failed (exit {exit.Code?.ToString() ?? exit.Signal ?? "unknown"}).");

            var executable = Path.Combine(output, ExecutableName("Veloce.Uci", engineRid));
            if (!File.Exists(executable))
                throw new RunnerException($"Publishing {kind} did not produce '{executable}'.");
        }
    }

    internal static string ExecutableName(string name, string rid) =>
        rid.StartsWith("win-", StringComparison.Ordinal) ? name + ".exe" : name;

    internal static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
    }

    private async Task<HashSet<string>> ArchiveAsync(Repository repo, string commit, string scratch, string destination, CancellationToken ct)
    {
        var entries = await ReadGitAsync(repo.Root, ct, ["ls-tree", "-r", "-z", commit, "--", .. EnginePaths]);
        var executable = new HashSet<string>(StringComparer.Ordinal);
        var matchedPaths = new List<string>();
        foreach (var entry in SplitPaths(entries))
        {
            var path = entry[(entry.IndexOf('\t') + 1)..];
            matchedPaths.Add(path);
            if (entry.StartsWith("100755 ", StringComparison.Ordinal))
                executable.Add(path);
            else if (!entry.StartsWith("100644 ", StringComparison.Ordinal))
                throw new RunnerException($"Unsupported engine source in {commit}: '{path}'.");
        }

        var archivePaths = EnginePaths.Where(prefix => matchedPaths.Any(path =>
            path == prefix || path.StartsWith(prefix + "/", StringComparison.Ordinal))).ToArray();
        if (archivePaths.Length == 0)
            throw new RunnerException($"No engine sources found in {commit}.");

        var tar = Path.Combine(scratch, Path.GetFileName(destination) + ".tar");
        await ReadGitAsync(repo.Root, ct, ["archive", "--format=tar", $"--output={tar}", commit, "--", .. archivePaths]);
        await TarFile.ExtractToDirectoryAsync(tar, destination, overwriteFiles: false, ct);
        return executable;
    }

    private async Task<HashSet<string>> CopyDirtyAsync(Repository repo, string destination, CancellationToken ct)
    {
        var index = await ReadGitAsync(repo.Root, ct, ["ls-files", "-v", "-z", "--stage", "--", .. EnginePaths]);
        var executable = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in SplitPaths(index))
        {
            var tab = entry.IndexOf('\t');
            var path = entry[(tab + 1)..];
            if (entry.AsSpan(2).StartsWith("100755 ", StringComparison.Ordinal))
                executable.Add(path);
            else if (!entry.AsSpan(2).StartsWith("100644 ", StringComparison.Ordinal))
                throw new RunnerException($"Unsupported indexed engine source '{path}'.");
            if (entry[0] is 'S' or 's' && !File.Exists(Path.Combine(repo.Root, path)))
                throw new RunnerException($"Missing skip-worktree engine source '{path}'.");
        }

        var paths = await ReadGitAsync(repo.Root, ct, ["ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", .. EnginePaths]);
        var regularPaths = SplitPaths(paths).Distinct(StringComparer.Ordinal).Where(relative => HasRegularPath(repo.Root, relative)).ToArray();

        foreach (var relative in regularPaths)
        {
            ct.ThrowIfCancellationRequested();
            var source = Path.Combine(repo.Root, relative);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(target, File.GetUnixFileMode(source));
        }

        return executable;
    }

    private static bool HasRegularPath(string root, string relative)
    {
        var parts = relative.Split('/');
        var path = root;
        for (var i = 0; i < parts.Length; i++)
        {
            path = Path.Combine(path, parts[i]);
            var entry = new FileInfo(path);
            var attributes = entry.Attributes;
            if (attributes == (FileAttributes)(-1))
                return false;
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new RunnerException($"Engine source '{relative}' contains a link or device.");
            if (attributes.HasFlag(FileAttributes.Directory) != (i < parts.Length - 1))
                return false;
        }

        return true;
    }

    private async Task<string> HashTreeAsync(Repository repo, string root, string gitdb, HashSet<string> indexedExecutable, CancellationToken ct)
    {
        var index = Path.Combine(gitdb, "index");
        File.Delete(index);
        var paths = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal);
        var indexInfo = new StringBuilder();
        foreach (var relative in paths)
        {
            var path = Path.Combine(root, relative);
            var oid = (await ReadAsync(PrivateGit("hash-object", "-w", "--no-filters", "--", path), ct)).Trim();
            var executable = OperatingSystem.IsWindows() ? indexedExecutable.Contains(relative)
                : File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute);
            indexInfo.Append(executable ? "100755 " : "100644 ").Append(oid).Append('\t').Append(relative).Append('\0');
        }

        if (indexInfo.Length > 0)
            await ReadAsync(PrivateGit("update-index", "-z", "--index-info"), ct, standardInput: indexInfo.ToString());

        return (await ReadAsync(PrivateGit("write-tree"), ct)).Trim();

        ProcessStartInfo PrivateGit(params string[] args)
        {
            var start = Git(repo.Root, ["-c", "core.splitIndex=false", .. args]);
            start.Environment["GIT_OBJECT_DIRECTORY"] = Path.Combine(gitdb, "objects");
            start.Environment["GIT_INDEX_FILE"] = index;
            return start;
        }
    }

    private static string[] SplitPaths(string output) => output.Split('\0', StringSplitOptions.RemoveEmptyEntries);

    private static ProcessStartInfo Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, ArgumentList = { "-C", root, "-c", "core.fsmonitor=false" } };
        foreach (var variable in GitLocationVariables)
            start.Environment.Remove(variable);
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (var argument in args)
            start.ArgumentList.Add(argument);

        return start;
    }

    private Task<string> ReadGitAsync(string root, CancellationToken ct, params string[] args) => ReadAsync(Git(root, args), ct);

    private async Task<string> ReadAsync(ProcessStartInfo start, CancellationToken ct, string? standardInput = null)
    {
        var result = await processes.CaptureAsync(start, ct, standardInput);
        ct.ThrowIfCancellationRequested();
        if (!Succeeded(result.Exit))
            throw new RunnerException($"Git command failed: {result.StandardError.Trim()}");

        return result.StandardOutput;
    }

    private static bool Succeeded(ChildExit exit) => exit is { Code: 0, Signal: null, Canceled: false };
}
