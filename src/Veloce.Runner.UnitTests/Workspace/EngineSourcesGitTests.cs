using System.Diagnostics;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;
using Veloce.Runner.Workspace;

namespace Veloce.Runner.UnitTests.Workspace;

public class EngineSourcesGitTests
{
    [Test]
    public async Task CapturesMatchingCleanAndDirtyTreesFromLinkedWorktreeWithoutWritingToGit()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var indexBefore = await File.ReadAllBytesAsync(await fixture.GitAsync("rev-parse", "--path-format=absolute", "--git-path", "index"));
        var refsBefore = await fixture.GitAsync("show-ref");
        var objectsBefore = ObjectFiles(fixture);
        var sources = new EngineSources(new ChildProcesses());
        var repo = await sources.FindRepositoryAsync(Path.Combine(fixture.Candidate, "src"), default);

        var clean = await sources.CaptureAsync(repo, SourcePolicy.Clean, withBaseline: true, Path.Combine(sandbox.Root, "clean"), default);
        var dirty = await sources.CaptureAsync(repo, SourcePolicy.Dirty, withBaseline: true, Path.Combine(sandbox.Root, "dirty"), default);

        await Assert.That(repo.Root).IsEqualTo(fixture.Candidate);
        await Assert.That(clean.Candidate.ProvenanceCommit).IsEqualTo(fixture.CandidateCommit);
        await Assert.That(clean.Baseline!.ProvenanceCommit).IsEqualTo(fixture.BaselineCommit);
        await Assert.That(clean.Candidate.TreeHash).IsEqualTo(dirty.Candidate.TreeHash);
        await Assert.That(clean.Candidate.TreeHash).IsNotEqualTo(clean.Baseline.TreeHash);
        await Assert.That(clean.Baseline.TreeHash).IsEqualTo(dirty.Baseline!.TreeHash);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(clean.Baseline.Root, "src/Veloce/engine.txt"))).IsEqualTo("baseline");
        await Assert.That(await fixture.GitAsync("show-ref")).IsEqualTo(refsBefore);
        await Assert.That(await File.ReadAllBytesAsync(await fixture.GitAsync("rev-parse", "--path-format=absolute", "--git-path", "index"))).IsEquivalentTo(indexBefore);
        await Assert.That(ObjectFiles(fixture)).IsEquivalentTo(objectsBefore);
        if (!OperatingSystem.IsWindows())
            await Assert.That(File.GetUnixFileMode(Path.Combine(clean.Candidate.Root, "src/Veloce.Uci/tool")).HasFlag(UnixFileMode.UserExecute)).IsTrue();
    }

    [Test]
    public async Task CandidateCommitsListOnlyCommitsThatChangeEngineInputsNewestFirst()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        RunnerFixture.Write(fixture.Candidate, "README.md", "docs only");
        await fixture.GitAsync("commit", "--quiet", "--all", "--message", "docs: readme only");
        RunnerFixture.Write(fixture.Candidate, "Directory.Build.props", "<Project />");
        await fixture.GitAsync("add", "--all");
        await fixture.GitAsync("commit", "--quiet", "--message", "build: shared props");
        var head = await fixture.GitAsync("rev-parse", "HEAD");

        var commits = await new EngineSources(new ChildProcesses())
            .EngineCommitsAsync(new Repository(fixture.Candidate, fixture.Main), fixture.BaselineCommit, head, default);

        await Assert.That(commits.Select(line => line[(line.IndexOf(' ') + 1)..]).SequenceEqual(["build: shared props", "candidate"])).IsTrue();
        await Assert.That(head.StartsWith(commits[0][..commits[0].IndexOf(' ')], StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ASignedCommitIsListedOnceWhenGitIsConfiguredToShowSignatures()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var key = Path.Combine(Path.GetFullPath(sandbox.Root), "signing_key");
        var keygen = await new ChildProcesses().CaptureAsync(new ProcessStartInfo("ssh-keygen", ["-q", "-t", "ed25519", "-N", "", "-f", key]), default);
        await Assert.That(keygen.Exit).IsEqualTo(RunnerFixture.Success);
        var allowedSigners = RunnerFixture.Write(sandbox.Root, "allowed_signers", $"runner@example.test {File.ReadAllText(key + ".pub").Trim()}\n");
        await fixture.GitAsync("config", "gpg.format", "ssh");
        await fixture.GitAsync("config", "user.signingkey", key + ".pub");
        await fixture.GitAsync("config", "gpg.ssh.allowedSignersFile", allowedSigners);
        await fixture.GitAsync("config", "log.showSignature", "true");
        RunnerFixture.Write(fixture.Candidate, "src/Veloce/engine.txt", "signed");
        await fixture.GitAsync("commit", "--quiet", "--all", "-S", "--message", "feat: signed search change");
        var head = await fixture.GitAsync("rev-parse", "HEAD");

        var commits = await new EngineSources(new ChildProcesses())
            .EngineCommitsAsync(new Repository(fixture.Candidate, fixture.Main), fixture.BaselineCommit, head, default);

        await Assert.That(commits.Select(line => line[(line.IndexOf(' ') + 1)..]).SequenceEqual(["feat: signed search change", "candidate"])).IsTrue();
    }

    [Test]
    public async Task FindsTheMainCheckoutFromALinkedWorktreeAndFromItself()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var sources = new EngineSources(new ChildProcesses());

        var fromWorktree = await sources.FindRepositoryAsync(Path.Combine(fixture.Candidate, "src"), default);
        var fromMain = await sources.FindRepositoryAsync(Path.Combine(fixture.Main, "src"), default);

        await Assert.That(fromWorktree).IsEqualTo(new Repository(fixture.Candidate, fixture.Main));
        await Assert.That(fromMain).IsEqualTo(new Repository(fixture.Main, fixture.Main));
    }

    [Test]
    public async Task DirtyCaptureUsesOnDiskBytesAndIgnoresIgnoredOrOutOfScopeFiles()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var repo = new Repository(fixture.Candidate, fixture.Main);
        var sources = new EngineSources(new ChildProcesses());
        var before = await sources.CaptureAsync(repo, SourcePolicy.Clean, withBaseline: true, Path.Combine(sandbox.Root, "before"), default);
        RunnerFixture.Write(repo.Root, "README.md", "modified outside scope");
        RunnerFixture.Write(repo.Root, "src/Veloce/bin/example.txt", "ignored");
        var irrelevant = await sources.CaptureAsync(repo, SourcePolicy.Dirty, withBaseline: true, Path.Combine(sandbox.Root, "irrelevant"), default);
        await Assert.That(irrelevant.Candidate.TreeHash).IsEqualTo(before.Candidate.TreeHash);
        await Assert.That(async () => await sources.CaptureAsync(repo, SourcePolicy.Clean, withBaseline: true, Path.Combine(sandbox.Root, "rejected"), default))
            .Throws<RunnerException>();

        RunnerFixture.Write(repo.Root, "src/Veloce/engine.txt", "staged");
        await fixture.GitAsync("add", "src/Veloce/engine.txt");
        RunnerFixture.Write(repo.Root, "src/Veloce/engine.txt", "unstaged");
        File.Delete(Path.Combine(repo.Root, "src/Veloce/delete.txt"));
        RunnerFixture.Write(repo.Root, "src/Veloce/extra file, with space.txt", "untracked");
        RunnerFixture.Write(repo.Root, "Directory.Build.props", "<Project />");
        var after = await sources.CaptureAsync(repo, SourcePolicy.Dirty, withBaseline: true, Path.Combine(sandbox.Root, "after"), default);

        await Assert.That(after.Candidate.TreeHash).IsNotEqualTo(before.Candidate.TreeHash);
        await Assert.That(after.Baseline!.TreeHash).IsEqualTo(before.Baseline!.TreeHash);
        await Assert.That(File.ReadAllText(Path.Combine(after.Candidate.Root, "src/Veloce/engine.txt"))).IsEqualTo("unstaged");
        await Assert.That(File.ReadAllText(Path.Combine(after.Candidate.Root, "src/Veloce/extra file, with space.txt"))).IsEqualTo("untracked");
        await Assert.That(File.ReadAllText(Path.Combine(after.Candidate.Root, "Directory.Build.props"))).IsEqualTo("<Project />");
        await Assert.That(File.Exists(Path.Combine(after.Candidate.Root, "src/Veloce/delete.txt"))).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(after.Candidate.Root, "src/Veloce/bin"))).IsFalse();
        await Assert.That(File.Exists(Path.Combine(after.Candidate.Root, "README.md"))).IsFalse();
    }

    [Test]
    [Arguments("skip-worktree")]
    [Arguments("gitlink")]
    [Arguments("symlink")]
    public async Task UnsafeDirtyEnginePathsAreRejected(string kind)
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var repo = new Repository(fixture.Candidate, fixture.Main);
        const string relative = "src/Veloce/delete.txt";
        var path = Path.Combine(repo.Root, relative);
        if (kind == "skip-worktree")
        {
            await fixture.GitAsync("update-index", "--skip-worktree", relative);
            File.Delete(path);
        }
        else if (kind == "gitlink")
        {
            await fixture.GitAsync("update-index", "--add", "--cacheinfo", $"160000,{fixture.BaselineCommit},src/Veloce/nested");
        }
        else
        {
            var oid = await fixture.GitAsync("rev-parse", "HEAD:src/Veloce/delete.txt");
            await fixture.GitAsync("update-index", "--add", "--cacheinfo", $"120000,{oid},src/Veloce/indexed-link");
        }

        var sources = new EngineSources(new ChildProcesses());
        await Assert.That(async () => await sources.CaptureAsync(repo, SourcePolicy.Dirty, withBaseline: true, Path.Combine(sandbox.Root, "rejected"), default))
            .Throws<RunnerException>();
    }

    [Test]
    public async Task MissingBaselineDoesNotCreateOne()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root, createBaseline: false);
        var sources = new EngineSources(new ChildProcesses());
        var refs = await fixture.GitAsync("show-ref");
        await Assert.That(async () => await sources.CaptureAsync(new Repository(fixture.Candidate, fixture.Main), SourcePolicy.Clean, withBaseline: true,
            Path.Combine(sandbox.Root, "missing-baseline"), default)).Throws<RunnerException>();
        await Assert.That(await fixture.GitAsync("show-ref")).IsEqualTo(refs);
    }

    [Test]
    public async Task PublishesFrozenSourcesWithCrossRidIsolatedOutputAndTreeVersion()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var scratch = Path.Combine(sandbox.Root, "job");
        var snapshots = await new EngineSources(new ChildProcesses()).CaptureAsync(new Repository(fixture.Candidate, fixture.Main), SourcePolicy.Clean, withBaseline: true, scratch, default);
        RunnerFixture.Write(fixture.Candidate, "src/Veloce/engine.txt", "after capture");
        var calls = new List<ProcessStartInfo>();
        var source = new EngineSources(new FakeProcesses
        {
            Stream = (start, _, _) =>
            {
                calls.Add(start);
                RunnerFixture.Write(start.ArgumentList[start.ArgumentList.IndexOf("--output") + 1], "Veloce.Uci.exe", "fake apphost");
                return Task.FromResult(RunnerFixture.Success);
            }
        });
        var engines = await source.PublishAsync(snapshots, EngineBuild.Standard, "win-x64", scratch, _ => { }, default);

        await Assert.That(engines).IsEqualTo(Path.Combine(scratch, "engines"));
        await Assert.That(calls.Count).IsEqualTo(2);
        foreach (var (index, kind, expected) in new[] { (0, "candidate", snapshots.Candidate), (1, "baseline", snapshots.Baseline!) })
        {
            var start = calls[index];
            await Assert.That(start.FileName).IsEqualTo("dotnet");
            await Assert.That(start.WorkingDirectory).IsEqualTo(expected.Root);
            string[] arguments = ["publish", "src/Veloce.Uci/Veloce.Uci.csproj", "--configuration", "Release", "--runtime", "win-x64",
                "--self-contained", "true", "--artifacts-path", Path.Combine(scratch, "build", kind), "--output", Path.Combine(scratch, "engines", kind),
                $"-p:MinVerVersionOverride=0.0.0-runner.g{expected.TreeHash[..12]}"];
            await Assert.That(start.ArgumentList.SequenceEqual(arguments)).IsTrue();
        }

        await Assert.That(File.ReadAllText(Path.Combine(calls[0].WorkingDirectory, "src/Veloce/engine.txt"))).IsEqualTo("candidate");
    }

    [Test]
    public async Task ACandidateCapturedWithoutABaselinePublishesOnlyTheCandidate()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var scratch = Path.Combine(sandbox.Root, "job");
        var snapshots = await new EngineSources(new ChildProcesses()).CaptureAsync(new Repository(fixture.Candidate, fixture.Main), SourcePolicy.Dirty,
            withBaseline: false, scratch, default);
        var outputs = new List<string>();
        var source = new EngineSources(new FakeProcesses
        {
            Stream = (start, _, _) =>
            {
                var output = start.ArgumentList[start.ArgumentList.IndexOf("--output") + 1];
                outputs.Add(output);
                RunnerFixture.Write(output, "Veloce.Uci", "fake apphost");
                return Task.FromResult(RunnerFixture.Success);
            }
        });

        await source.PublishAsync(snapshots, EngineBuild.Standard, "linux-x64", scratch, _ => { }, default);

        await Assert.That(snapshots.Baseline).IsNull();
        await Assert.That(outputs.SequenceEqual([Path.Combine(scratch, "engines", "candidate")])).IsTrue();
    }

    [Test]
    public async Task ATuningBuildPublishesWithTheTuneProperty()
    {
        using var sandbox = new RunnerFixture();
        var fixture = await LinkedGitFixture.CreateAsync(sandbox.Root);
        var scratch = Path.Combine(sandbox.Root, "job");
        var snapshots = await new EngineSources(new ChildProcesses()).CaptureAsync(new Repository(fixture.Candidate, fixture.Main), SourcePolicy.Clean,
            withBaseline: false, scratch, default);
        var calls = new List<ProcessStartInfo>();
        var source = new EngineSources(new FakeProcesses
        {
            Stream = (start, _, _) =>
            {
                calls.Add(start);
                RunnerFixture.Write(start.ArgumentList[start.ArgumentList.IndexOf("--output") + 1], "Veloce.Uci", "fake apphost");
                return Task.FromResult(RunnerFixture.Success);
            }
        });

        await source.PublishAsync(snapshots, EngineBuild.Tuning, "linux-x64", scratch, _ => { }, default);

        await Assert.That(calls.Single().ArgumentList.Last()).IsEqualTo("-p:VeloceTune=true");
    }

    private static string[] ObjectFiles(LinkedGitFixture fixture) =>
        [.. Directory.EnumerateFiles(Path.Combine(fixture.Main, ".git", "objects"), "*", SearchOption.AllDirectories)];
}

internal sealed record LinkedGitFixture(string Main, string Candidate, string BaselineCommit, string CandidateCommit)
{
    public static async Task<LinkedGitFixture> CreateAsync(string root, bool createBaseline = true)
    {
        root = Path.GetFullPath(root);
        var main = Directory.CreateDirectory(Path.Combine(root, "main")).FullName;
        var candidate = Path.Combine(root, "candidate worktree");
        await GitAsync(main, "init", "--initial-branch=main", "--quiet");
        RunnerFixture.Write(main, "Veloce.slnx", "<Solution />");
        RunnerFixture.Write(main, "global.json", "{}");
        RunnerFixture.Write(main, ".gitignore", "bin/\nartifacts/\n");
        RunnerFixture.Write(main, "README.md", "documentation");
        RunnerFixture.Write(main, "src/Veloce/engine.txt", "baseline");
        RunnerFixture.Write(main, "src/Veloce/delete.txt", "delete me");
        RunnerFixture.Write(main, "src/Veloce.Uci/Veloce.Uci.csproj", "<Project />");
        var executable = RunnerFixture.Write(main, "src/Veloce.Uci/tool", "executable");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var baselineCommit = await CommitAsync(main, "baseline");
        if (createBaseline)
            await GitAsync(main, "worktree", "add", "--quiet", "-b", "baseline", Path.Combine(root, "baseline worktree"), baselineCommit);

        RunnerFixture.Write(main, "src/Veloce/engine.txt", "candidate");
        var candidateCommit = await CommitAsync(main, "candidate", baselineCommit);
        await GitAsync(main, "worktree", "add", "--quiet", "-b", "candidate", candidate, candidateCommit);
        return new LinkedGitFixture(main, candidate, baselineCommit, candidateCommit);
    }

    public Task<string> GitAsync(params string[] args) => GitAsync(Candidate, args);

    private static async Task<string> CommitAsync(string directory, string message, string? parent = null)
    {
        await GitAsync(directory, "add", "-A");
        var tree = await GitAsync(directory, "write-tree");
        var commit = await GitAsync(directory, parent is null ? ["commit-tree", tree, "-m", message] : ["commit-tree", tree, "-p", parent, "-m", message]);
        await GitAsync(directory, "update-ref", "HEAD", commit);
        return commit;
    }

    private static async Task<string> GitAsync(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, ArgumentList = { "-C", directory } };
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_AUTHOR_NAME"] = start.Environment["GIT_COMMITTER_NAME"] = "Veloce Runner Tests";
        start.Environment["GIT_AUTHOR_EMAIL"] = start.Environment["GIT_COMMITTER_EMAIL"] = "runner@example.test";
        foreach (var argument in args)
            start.ArgumentList.Add(argument);
        var result = await new ChildProcesses().CaptureAsync(start, default);
        if (result.Exit != RunnerFixture.Success)
            throw new InvalidOperationException($"Fixture Git failed ({string.Join(' ', args)}): {result.StandardError}");
        return result.StandardOutput.TrimEnd('\r', '\n');
    }
}
