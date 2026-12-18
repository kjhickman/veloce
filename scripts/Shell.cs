using System.Diagnostics;
using System.Runtime.CompilerServices;

static class Shell
{
    public static readonly string Root = Path.GetFullPath(Path.Combine((string)AppContext.GetData("EntryPointFileDirectoryPath")!, ".."));

    public static readonly string[] TuneOptions = ["-p:VeloceTune=true", "--artifacts-path", Path.Combine(Root, "artifacts", "build", "tune")];

    [ModuleInitializer]
    internal static void ClearInheritedGitEnvironment()
    {
        foreach (var variable in Run("git", "rev-parse", "--local-env-vars").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            Environment.SetEnvironmentVariable(variable, null);
    }

    public static string Publish(string kind, params string[] options)
    {
        var source = Root;
        if (kind == "baseline")
        {
            source = Path.Combine(Root, "worktrees", "baseline");
            CheckoutBaseline(source);
        }

        var output = Path.Combine(Root, "artifacts", "engines", kind);
        Run("dotnet", ["publish", Path.Combine(source, "src", "Veloce.Uci", "Veloce.Uci.csproj"), "--configuration", "Release",
            "--use-current-runtime", "--self-contained", "true", "--output", output, .. options]);
        var engine = Path.Combine(output, OperatingSystem.IsWindows() ? "Veloce.Uci.exe" : "Veloce.Uci");
        return File.Exists(engine) ? engine : Fail<string>($"Published engine was not found: {engine}");
    }

    public static long Bench(string kind, params string[] options)
    {
        var engine = Publish(kind, options);
        var line = Run(engine, "bench").Split('\n').LastOrDefault(l => l.StartsWith("Bench: ", StringComparison.Ordinal))
            ?? Fail<string>($"{kind} engine printed no Bench line.");
        Console.WriteLine($"{kind}: {line}");
        return long.Parse(line.Split(' ')[1]);
    }

    public static string Run(string file, params string[] arguments)
    {
        var result = Process.RunAndCaptureText(file, arguments);
        return result.ExitStatus.ExitCode == 0 ? result.StandardOutput : Fail<string>(result.StandardOutput + result.StandardError);
    }

    public static void Stream(string file, params string[] arguments)
    {
        var status = Process.Run(file, arguments);
        if (status.ExitCode != 0)
            Environment.Exit(status.ExitCode);
    }

    public static T Fail<T>(string message)
    {
        Console.Error.WriteLine(message);
        Environment.Exit(1);
        return default!;
    }

    static void CheckoutBaseline(string worktree)
    {
        if (Process.Run("git", ["-C", Root, "rev-parse", "--verify", "--quiet", "baseline"], silent: true).ExitCode != 0)
            Run("git", "-C", Root, "branch", "baseline", "HEAD");
        if (!Path.Exists(worktree))
        {
            Run("git", "-C", Root, "worktree", "add", "--detach", worktree, "baseline");
            return;
        }

        var status = Process.RunAndCaptureText("git", ["-C", worktree, "status", "--porcelain"]);
        if (status.ExitStatus.ExitCode != 0)
            Fail<string>($"Existing baseline worktree is not a git worktree: {worktree}");
        if (status.StandardOutput.Length > 0)
            Fail<string>($"Baseline worktree has local changes: {worktree}");
        Run("git", "-C", worktree, "checkout", "--detach", "baseline");
        Run("git", "-C", worktree, "reset", "--hard", "baseline");
    }
}
