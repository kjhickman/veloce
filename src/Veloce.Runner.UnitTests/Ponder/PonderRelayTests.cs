using TUnit.Assertions.Enums;
using Veloce.Runner.Ponder;

namespace Veloce.Runner.UnitTests.Ponder;

public class PonderRelayTests
{
    [Test]
    public async Task TheRelayAnswersTheGuiQuitsTheEngineWhenTheGuiClosesAndReturnsTheEngineExitCode()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var sandbox = new RunnerFixture();
        var engine = RunnerFixture.Write(sandbox.Root, "engine.sh", """
            #!/bin/sh
            while IFS= read -r line; do
              case "$line" in
                "go ponder"*) ;;
                go*) echo "info depth 1 pv e2e4"; echo "bestmove e2e4 ponder e7e5" ;;
                stop) echo "bestmove e7e5" ;;
                quit) exit 3 ;;
              esac
            done
            exit 9
            """);
        File.SetUnixFileMode(engine, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var gui = new StringReader("position startpos\ngo wtime 1000 btime 1000\n");
        await using var guiOutput = new StringWriter();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var code = await PonderRelay.RunAsync(engine, gui, guiOutput, TimeProvider.System, cts.Token);

        await Assert.That(code).IsEqualTo(3);
        await Assert.That(guiOutput.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
            .IsEquivalentTo(["info depth 1 pv e2e4", "bestmove e2e4 ponder e7e5"], CollectionOrdering.Matching);
    }
}
