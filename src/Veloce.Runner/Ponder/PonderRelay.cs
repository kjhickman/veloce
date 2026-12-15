using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Channels;
using Veloce.Runner.Domain;

namespace Veloce.Runner.Ponder;

internal static class PonderRelay
{
    public const string CommandName = "__ponder";

    public static async Task<int> RunAsync(string enginePath, TextReader gui, TextWriter guiOutput, TimeProvider time, CancellationToken ct)
    {
        using var engine = Start(enginePath);
        try
        {
            var engineInput = engine.StandardInput;
            engineInput.AutoFlush = true;
            engineInput.NewLine = "\n";
            var lines = Channel.CreateUnbounded<(Peer From, string? Line)>(new UnboundedChannelOptions { SingleReader = true });
            Pump(gui, Peer.Gui);
            Pump(engine.StandardOutput, Peer.Engine);

            var proxy = new PonderProxy();
            var started = time.GetTimestamp();
            await foreach (var (from, line) in lines.Reader.ReadAllAsync(ct))
            {
                if (from == Peer.Engine && line is null)
                    break;

                var now = time.GetElapsedTime(started);
                var sends = from == Peer.Gui ? proxy.FromGui(line ?? "quit", now) : proxy.FromEngine(line!, now);
                foreach (var send in sends)
                    (send.To == Peer.Engine ? engineInput : guiOutput).WriteLine(send.Line);
            }

            await engine.WaitForExitAsync(ct);
            return engine.ExitCode;

            void Pump(TextReader reader, Peer from) => _ = Task.Run(() =>
            {
                try
                {
                    while (reader.ReadLine() is { } line)
                        lines.Writer.TryWrite((from, line));
                }
                finally
                {
                    lines.Writer.TryWrite((from, null));
                }
            }, CancellationToken.None);
        }
        finally
        {
            if (!engine.HasExited)
                engine.Kill(entireProcessTree: true);
        }
    }

    private static Process Start(string enginePath)
    {
        try
        {
            return Process.Start(new ProcessStartInfo(enginePath) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        }
        catch (Win32Exception ex)
        {
            throw new RunnerException($"Cannot run '{enginePath}': {ex.Message}", ex);
        }
    }
}
