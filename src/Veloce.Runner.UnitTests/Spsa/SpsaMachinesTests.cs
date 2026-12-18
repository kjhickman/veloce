using System.Collections.Immutable;
using Veloce.Runner.Domain;
using Veloce.Runner.Execution;
using Veloce.Runner.Processes;
using Veloce.Runner.Remote;
using Veloce.Runner.Spsa;

namespace Veloce.Runner.UnitTests.Spsa;

public class SpsaMachinesTests
{
    private static readonly ImmutableArray<string> Arguments = ["-engine", "name=plus", "cmd=/work/it's/Veloce.Uci", "-rounds", "8"];

    [Test]
    public async Task TunablesAreTheEnginesPrefixedSpinOptionsInDeclarationOrder()
    {
        var parameters = TuningBuildOptions.Parse([
            "id name Veloce 0.0.0-tune", "id author Kyle",
            "option name Hash type spin default 16 min 1 max 16384",
            "option name Threads type spin default 1 min 1 max 256",
            "option name Move Overhead type spin default 10 min 0 max 5000",
            "option name UCI_Chess960 type check default false",
            "option name Tune_ReverseFutilityMargin type spin default 80 min 30 max 330",
            "  option name Tune_HistoryMalus type spin default -12 min -64 max 0\r"
        ]);

        await Assert.That(parameters.SequenceEqual([
            new SpsaParameter("Tune_ReverseFutilityMargin", 80, 30, 330, 80),
            new SpsaParameter("Tune_HistoryMalus", -12, -64, 0, -12)
        ])).IsTrue();
    }

    [Test]
    public async Task AnEngineWithoutTunablesIsNotATuningBuild()
    {
        await Assert.That(() => TuningBuildOptions.Parse(["id name Veloce 1.2.3", "option name Hash type spin default 16 min 1 max 16384"]))
            .Throws<RunnerException>().WithMessage("The engine declares no Tune_ options, so it is not a tuning build.");
    }

    [Test]
    [Arguments("option name Tune_Mode type combo default fast var fast var slow")]
    [Arguments("option name Tune_Margin type spin default 80 min 330 max 30")]
    [Arguments("option name Tune_Margin type spin default 400 min 30 max 330")]
    [Arguments("option name Tune_ReverseFutilityMargin type spin default 80 min 30 max 330")]
    public async Task ATunableTheRunnerCannotTuneFailsInsteadOfBeingDropped(string line)
    {
        await Assert.That(() => TuningBuildOptions.Parse(["option name Tune_ReverseFutilityMargin type spin default 80 min 30 max 330", line]))
            .Throws<RunnerException>().WithMessageContaining(line);
    }

    [Test]
    public async Task TheUciReplyIsReadFromTheMachinesEngineUpToUciok()
    {
        var parameters = await TuningBuildOptions.ReadAsync(new FakeSpsaMachine().StartEngine(), TimeProvider.System, default);
        var silent = new FakeSpsaMachine { UciReply = ["id name Veloce"] };

        await Assert.That(parameters.Select(parameter => parameter.Name).SequenceEqual(["Tune_ReverseFutilityMargin", "Tune_QuietMovePruningMaxDepth"])).IsTrue();
        await Assert.That(async () => await TuningBuildOptions.ReadAsync(silent.StartEngine(), TimeProvider.System, default))
            .Throws<RunnerException>().WithMessageContaining("closed before answering 'uci'");
    }

    [Test]
    public async Task ASelectionKeepsDeclarationOrderAndMovesStartsOffTheDefaults()
    {
        ImmutableArray<SpsaParameter> declared = [SpsaFixture.Margin, SpsaFixture.Depth, new("Tune_HistoryMalus", -12, -64, 0, -12)];

        var all = TuningBuildOptions.Select(declared, [], []);
        var chosen = TuningBuildOptions.Select(declared, ["Tune_HistoryMalus", "Tune_ReverseFutilityMargin"], [new("Tune_ReverseFutilityMargin", 300)]);

        await Assert.That(all.SequenceEqual(declared)).IsTrue();
        await Assert.That(chosen.SequenceEqual([SpsaFixture.Margin with { Start = 300 }, declared[2]])).IsTrue();
    }

    [Test]
    public async Task ASelectionOutsideWhatTheBuildDeclaresIsAUsageError()
    {
        ImmutableArray<SpsaParameter> declared = [SpsaFixture.Margin, SpsaFixture.Depth];

        await Assert.That(() => TuningBuildOptions.Select(declared, ["Tune_Missing"], [])).Throws<UsageException>().WithMessage(
            "The tuning build declares no Tune_Missing. It declares: Tune_ReverseFutilityMargin, Tune_QuietMovePruningMaxDepth.");
        await Assert.That(() => TuningBuildOptions.Select(declared, [], [new("Tune_Other", 3)])).Throws<UsageException>();
        await Assert.That(() => TuningBuildOptions.Select(declared, [], [new("Tune_ReverseFutilityMargin", 331)])).Throws<UsageException>()
            .WithMessage("--start Tune_ReverseFutilityMargin=331 is outside 30..330.");
        await Assert.That(() => TuningBuildOptions.Select(declared, ["Tune_QuietMovePruningMaxDepth"], [new("Tune_ReverseFutilityMargin", 300)]))
            .Throws<UsageException>().WithMessage("--start Tune_ReverseFutilityMargin needs Tune_ReverseFutilityMargin in --only.");
    }

    [Test]
    public async Task ASessionRequiresTheBuildToDeclareEveryPlannedTunableUnchanged()
    {
        ImmutableArray<SpsaParameter> planned = [SpsaFixture.Margin with { Start = 300 }];

        TuningBuildOptions.Require([SpsaFixture.Depth, SpsaFixture.Margin], planned);

        await Assert.That(() => TuningBuildOptions.Require([SpsaFixture.Depth], planned)).Throws<RunnerException>()
            .WithMessage("The tuning build does not declare Tune_ReverseFutilityMargin as planned (default 80, range 30..330).");
        await Assert.That(() => TuningBuildOptions.Require([SpsaFixture.Margin with { Max = 400 }], planned)).Throws<RunnerException>();
    }

    [Test]
    public async Task ALocalBatchRunsFastchessInItsOwnDirectoryAndReturnsThePgnItSaved()
    {
        using var sandbox = new RunnerFixture();
        var directories = new List<string>();
        var processes = new FakeProcesses
        {
            Capture = (start, _, _) =>
            {
                directories.Add(start.WorkingDirectory);
                File.WriteAllText(Path.Combine(start.WorkingDirectory, "games.pgn"), $"pgn of {string.Join(' ', start.ArgumentList)}");
                File.WriteAllText(Path.Combine(start.WorkingDirectory, "config.json"), "{}");
                return Task.FromResult(new CapturedChild(RunnerFixture.Success, $"ran {start.FileName}", "warnings"));
            }
        };
        var machine = new LocalSpsaMachine(processes, "/bin/fastchess", "/engines/Veloce.Uci", "/books/book.epd", sandbox.Root);

        var first = await machine.RunBatchAsync(41, Arguments, default);
        var second = await machine.RunBatchAsync(42, Arguments, default);

        await Assert.That(first).IsEqualTo(new SpsaBatchOutput(RunnerFixture.Success, "ran /bin/fastchess", "warnings",
            "pgn of -engine name=plus cmd=/work/it's/Veloce.Uci -rounds 8"));
        await Assert.That(directories.SequenceEqual([Path.Combine(sandbox.Root, "batches", "41"), Path.Combine(sandbox.Root, "batches", "42")])).IsTrue();
        await Assert.That(directories.Any(Directory.Exists)).IsFalse();
        await Assert.That(second.Pgn).IsEqualTo(first.Pgn);
    }

    [Test]
    public async Task ALocalBatchThatSavedNoGamesHasAnEmptyPgnAndLeavesNothingBehind()
    {
        using var sandbox = new RunnerFixture();
        var processes = new FakeProcesses
        {
            Capture = (_, _, _) => Task.FromResult(new CapturedChild(new ChildExit(1, null, false), "", "Fatal; cannot open book"))
        };
        var machine = new LocalSpsaMachine(processes, "/bin/fastchess", "/engines/Veloce.Uci", "/books/book.epd", sandbox.Root);

        var output = await machine.RunBatchAsync(0, Arguments, default);

        await Assert.That(output).IsEqualTo(new SpsaBatchOutput(new ChildExit(1, null, false), "", "Fatal; cannot open book", ""));
        await Assert.That(Directory.Exists(Path.Combine(sandbox.Root, "batches", "0"))).IsFalse();
    }

    [Test]
    public async Task ARemoteBatchIsOneSshCommandThatPlaysPrintsThePgnAndCleansUp()
    {
        using var sandbox = new RunnerFixture();
        var commands = new List<string>();
        var processes = new FakeProcesses
        {
            Capture = (start, _, _) =>
            {
                commands.Add($"{start.FileName} {start.ArgumentList[^2]} {start.ArgumentList[^1]}");
                return Task.FromResult(new CapturedChild(new ChildExit(3, null, false),
                    $"Finished match\n\n{SshSpsaMachine.PgnMarker}\n[Event \"Fastchess Tournament\"]\n\n1. e4 e5 1/2-1/2\n", "Warning; slow"));
            }
        };

        var output = await Remote(sandbox, processes).RunBatchAsync(41, Arguments, default);

        var directory = $"'/work/{SpsaFixture.Id}/batches/41'";
        await Assert.That(commands.Single()).IsEqualTo($"ssh ubuntu@198.51.100.20 mkdir -p {directory} && cd {directory} || exit 1; "
            + "'/usr/local/bin/fastchess' '-engine' 'name=plus' 'cmd=/work/it'\\''s/Veloce.Uci' '-rounds' '8'; rc=$?; "
            + $"printf '\\n%s\\n' '{SshSpsaMachine.PgnMarker}'; cat games.pgn 2>/dev/null; cd / && rm -rf {directory}; exit $rc");
        await Assert.That(output).IsEqualTo(new SpsaBatchOutput(new ChildExit(3, null, false), "Finished match\n", "Warning; slow",
            "[Event \"Fastchess Tournament\"]\n\n1. e4 e5 1/2-1/2\n"));
    }

    [Test]
    public async Task ARemoteBatchWhoseConnectionDroppedKeepsItsOutputAndHasNoPgn()
    {
        using var sandbox = new RunnerFixture();
        var dropped = new CapturedChild(new ChildExit(255, null, false), "Started game 1 of 16 (plus vs minus)\n",
            "Connection to 198.51.100.20 closed by remote host.");
        var processes = new FakeProcesses { Capture = (_, _, _) => Task.FromResult(dropped) };

        var output = await Remote(sandbox, processes).RunBatchAsync(41, Arguments, default);

        await Assert.That(output).IsEqualTo(new SpsaBatchOutput(dropped.Exit, dropped.StandardOutput, dropped.StandardError, ""));
        await Assert.That(SpsaBatch.Read(output, pairs: 8)).IsEqualTo(
            new BatchReading.Lost("fastchess ended with exit 255. Connection to 198.51.100.20 closed by remote host."));
    }

    [Test]
    public async Task ARemoteMachineUsesTheImagesFastchessAndBookAndTheStagedEngine()
    {
        using var sandbox = new RunnerFixture();
        var book = OpeningBooks.UhoLichess.Book;
        var commands = new List<string>();
        var hash = book.Sha256;
        var processes = new FakeProcesses
        {
            Capture = (start, _, _) =>
            {
                commands.Add(start.ArgumentList[^1]);
                return Task.FromResult(new CapturedChild(RunnerFixture.Success, $"{hash}  /opt/veloce/books/{book.File}\n", ""));
            },
            Stream = (start, onLine, _) =>
            {
                commands.Add(start.ArgumentList[^1]);
                onLine(new RunLine("Engine passed all compliance checks.", false));
                return Task.FromResult(RunnerFixture.Success);
            },
            Conversation = start =>
            {
                commands.Add(start.ArgumentList[^1]);
                return new FakeEngine();
            }
        };
        var machine = Remote(sandbox, processes);
        var lines = new List<string>();

        await machine.RequireBookAsync(book, default);
        var compliance = await machine.CheckComplianceAsync(line => lines.Add(line.Text), default);
        await using var engine = machine.StartEngine();
        hash = new string('0', 64);

        await Assert.That(commands.SequenceEqual([
            $"exec 'sha256sum' '--' '/opt/veloce/books/{book.File}'",
            $"exec '/usr/local/bin/fastchess' '--compliance' '/work/{SpsaFixture.Id}/candidate/Veloce.Uci'",
            $"exec '/work/{SpsaFixture.Id}/candidate/Veloce.Uci'"
        ])).IsTrue();
        await Assert.That(compliance).IsEqualTo(RunnerFixture.Success);
        await Assert.That(lines.Single()).IsEqualTo("Engine passed all compliance checks.");
        await Assert.That(machine.Deadline).IsEqualTo(SpsaFixture.PlannedAt.AddHours(5));
        await Assert.That(machine.LaunchSpacing).IsGreaterThan(TimeSpan.Zero);
        await Assert.That(async () => await machine.RequireBookAsync(book, default)).Throws<RunnerException>()
            .WithMessageContaining("does not match the pinned SHA-256");
    }

    private static SshSpsaMachine Remote(RunnerFixture sandbox, FakeProcesses processes) => new(processes,
        new RemoteMachine(new SshEndpoint("198.51.100.20", Path.Combine(sandbox.Root, "client"), Path.Combine(sandbox.Root, "known_hosts")),
            SpsaFixture.PlannedAt.AddHours(5), "c7a.16xlarge", "i-0123456789abcdef0 (us-east-2a)"),
        SpsaFixture.Id, OpeningBooks.UhoLichess.Book);
}
