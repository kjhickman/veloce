using System.Text.RegularExpressions;
using Veloce.Runner.Remote;

namespace Veloce.Runner.UnitTests.Remote;

public class RemoteLayoutTests
{
    [Test]
    public async Task StopStageWatchdogMatchesRemoteJobScriptDefault()
    {
        var script = await File.ReadAllTextAsync(Path.Combine(RunnerFixture.FindRepositoryRoot(), "tools", "runner", "remote-job.sh"));
        var match = Regex.Match(script, @"\$\{VELOCE_STAGE_STOP_CMD:-([^}]+)\}");

        await Assert.That(match.Success).IsTrue();
        await Assert.That(match.Groups[1].Value).IsEqualTo(RemoteLayout.StopStageWatchdog);
        await Assert.That(RemoteLayout.StopStageWatchdog).Contains($"{RemoteLayout.StageWatchdogUnit}.timer");
    }
}
