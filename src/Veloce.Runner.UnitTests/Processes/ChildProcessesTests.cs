using System.Diagnostics;
using System.Globalization;
using Veloce.Runner.Domain;
using Veloce.Runner.Processes;

namespace Veloce.Runner.UnitTests.Processes;

public class ChildProcessesTests
{
    [Test]
    public async Task CaptureReturnsBothStreamsAndTheExitCode()
    {
        var result = await new ChildProcesses().CaptureAsync(Shell(
            "printf 'output'; printf 'diagnostic' >&2; exit 7", "echo output & echo diagnostic 1>&2 & exit /b 7"),
            CancellationToken.None);

        await Assert.That(result.StandardOutput.Trim()).IsEqualTo("output");
        await Assert.That(result.StandardError.Trim()).IsEqualTo("diagnostic");
        await Assert.That(result.Exit).IsEqualTo(new ChildExit(7, null, false));
    }

    [Test]
    public async Task CaptureCanSendInputAndClosesTheInputPipe()
    {
        Skip.When(OperatingSystem.IsWindows(), "This fixture uses POSIX cat.");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var result = await new ChildProcesses().CaptureAsync(Shell("cat; printf 'finished' >&2"), cts.Token,
            "one line\na second line\n");

        await Assert.That(result.StandardOutput).IsEqualTo("one line\na second line\n");
        await Assert.That(result.StandardError).IsEqualTo("finished");
        await Assert.That(result.Exit).IsEqualTo(new ChildExit(0, null, false));
    }

    [Test]
    public async Task StreamLabelsBothStreamsAndDrainsBeforeReturning()
    {
        var lines = new List<RunLine>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await new ChildProcesses().StreamAsync(Shell("printf 'out\n'; printf 'err' >&2; exit 5",
            "echo out& echo err 1>&2& exit /b 5"), lines.Add, cts.Token);

        await Assert.That(lines.Select(line => new RunLine(line.Text.TrimEnd(), line.IsError)))
            .IsEquivalentTo([new RunLine("out", false), new RunLine("err", true)]);
        await Assert.That(result).IsEqualTo(new ChildExit(5, null, false));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task StreamCancellationReapsChildAndDrainsRemainingOutput(bool ignoreInterrupt)
    {
        Skip.When(OperatingSystem.IsWindows(), "This fixture tests POSIX SIGINT handling.");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var lines = new List<RunLine>();
        var pid = 0;
        var command = ignoreInterrupt
            ? "trap '' INT; sleep 60 & printf '%s\n' \"$$\"; wait"
            : "trap 'printf interrupted >&2; exit 42' INT; printf '%s\n' \"$$\"; while :; do sleep 0.05; done";

        var result = await new ChildProcesses().StreamAsync(Shell(command), line =>
        {
            lines.Add(line);
            if (!line.IsError && int.TryParse(line.Text, NumberStyles.None, CultureInfo.InvariantCulture, out pid))
                cts.Cancel();
        }, cts.Token);

        await Assert.That(pid).IsGreaterThan(0);
        await Assert.That(result.Canceled).IsTrue();
        await Assert.That(IsRunning(pid)).IsFalse();
        if (ignoreInterrupt)
        {
            await Assert.That(result.Signal).IsEqualTo("SIGKILL");
        }
        else
        {
            await Assert.That(result.Code).IsEqualTo(42);
            await Assert.That(lines.Contains(new RunLine("interrupted", true))).IsTrue();
        }
    }

    [Test]
    public async Task ConverseExchangesLinesAndDrainsStandardErrorOnClose()
    {
        Skip.When(OperatingSystem.IsWindows(), "This fixture uses POSIX sh.");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var conversation = new ChildProcesses().Converse(Shell(
            "read line; printf 'got:%s\\n' \"$line\"; printf 'stderr-note\\n' >&2; exit 3"));

        await conversation.SendAsync("ping", cts.Token);
        var reply = await conversation.ReadLineAsync(cts.Token);
        var eof = await conversation.ReadLineAsync(cts.Token);
        var exit = await conversation.CloseAsync(cts.Token);

        await Assert.That(reply).IsEqualTo("got:ping");
        await Assert.That(eof).IsNull();
        await Assert.That(exit).IsEqualTo(new ChildExit(3, null, false));
        await Assert.That(conversation.StandardError).IsEqualTo("stderr-note");
    }

    [Test]
    public async Task ConverseEarlyDisposeKillsRunningChildCleanly()
    {
        Skip.When(OperatingSystem.IsWindows(), "This fixture uses POSIX sh.");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int pid;
        await using (var conversation = new ChildProcesses().Converse(Shell("printf '%s\\n' \"$$\"; sleep 60")))
        {
            var line = await conversation.ReadLineAsync(cts.Token);
            pid = int.Parse(line!, CultureInfo.InvariantCulture);
        }

        await Assert.That(IsRunning(pid)).IsFalse();
    }

    [Test]
    public async Task MissingExecutableReportsOperationalFailure()
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")));

        await Assert.That(async () => { await new ChildProcesses().CaptureAsync(start, CancellationToken.None); }).Throws<RunnerException>();
    }

    private static ProcessStartInfo Shell(string command, string windowsCommand = "") => OperatingSystem.IsWindows()
        ? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/d", "/c", windowsCommand } }
        : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command } };

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
