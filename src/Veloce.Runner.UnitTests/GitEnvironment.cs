using System.Diagnostics;

namespace Veloce.Runner.UnitTests;

public static class GitEnvironment
{
    [Before(Assembly)]
    public static void ClearInheritedRepository()
    {
        var variables = Process.RunAndCaptureText("git", ["rev-parse", "--local-env-vars"]).StandardOutput;
        foreach (var variable in variables.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            Environment.SetEnvironmentVariable(variable, null);
    }
}
