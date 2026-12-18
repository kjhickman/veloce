#!/usr/bin/env dotnet
#:include Shell.cs
using System.Diagnostics;
using System.Threading.Channels;

string? engine = null;
var tune = false;
var timeout = TimeSpan.FromSeconds(60);
var commands = new List<string> { "uci" };
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--engine":
            engine = args[++i];
            break;
        case "--tune":
            tune = true;
            break;
        case "--timeout":
            timeout = TimeSpan.FromSeconds(double.Parse(args[++i]));
            break;
        default:
            commands.Add(args[i]);
            break;
    }
}

engine ??= tune ? Shell.Publish("tune", Shell.TuneOptions) : Shell.Publish("candidate");
var clock = Stopwatch.StartNew();
using var process = Process.Start(new ProcessStartInfo(engine) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
var output = Channel.CreateUnbounded<string>();
_ = Task.Run(async () =>
{
    while (await process.StandardOutput.ReadLineAsync() is { } line)
        output.Writer.TryWrite(line);
    output.Writer.Complete();
});

var searching = false;
foreach (var step in commands.Select(ToStep))
{
    switch (step)
    {
        case Send send:
            await Run(send);
            break;
        case Pause pause:
            await Receive(null, pause.Duration, null);
            break;
    }
}

if (searching && ToStep("stop") is Send stop)
    await Run(stop);
Write('>', "quit");
process.StandardInput.WriteLine("quit");
await Receive(null, timeout, "engine did not exit after 'quit'");
process.WaitForExit();
return process.ExitCode;

async Task Run(Send send)
{
    Write('>', send.Line);
    process.StandardInput.WriteLine(send.Line);
    if (send.Line.StartsWith("go", StringComparison.Ordinal))
        searching = true;
    if (send.Until is { } until)
        await Receive(until, timeout, $"no '{until}' within {timeout.TotalSeconds:0.#} s after '{send.Line}'");
}

async Task Receive(string? until, TimeSpan limit, string? timeoutMessage)
{
    using var expiry = new CancellationTokenSource(limit);
    try
    {
        await foreach (var line in output.Reader.ReadAllAsync(expiry.Token))
        {
            Write('<', line);
            if (line.StartsWith("bestmove", StringComparison.Ordinal))
                searching = false;
            if (until is not null && line.Split(' ')[0] == until)
                return;
        }
    }
    catch (OperationCanceledException) when (timeoutMessage is null)
    {
        return;
    }
    catch (OperationCanceledException)
    {
        Abort($"timeout: {timeoutMessage}");
    }

    if (until is not null)
        Abort($"engine exited while waiting for '{until}'");
}

void Write(char direction, string line) => Console.WriteLine($"{clock.ElapsedMilliseconds,6} {direction} {line}");

void Abort(string message)
{
    process.Kill(entireProcessTree: true);
    Console.WriteLine(message);
    Environment.Exit(1);
}

static Step ToStep(string command)
{
    var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    return words switch
    {
        ["wait", var ms] => new Pause(TimeSpan.FromMilliseconds(int.Parse(ms))),
        ["uci"] => new Send(command, "uciok"),
        ["isready"] => new Send(command, "readyok"),
        ["go", ..] when !words.Contains("infinite") && !words.Contains("ponder") => new Send(command, "bestmove"),
        ["stop"] => new Send(command, "bestmove"),
        _ => new Send(command, null),
    };
}

abstract record Step;

record Send(string Line, string? Until) : Step;

record Pause(TimeSpan Duration) : Step;
