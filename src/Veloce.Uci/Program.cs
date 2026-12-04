using Veloce.Engine;
using Veloce.Uci.Commands;

namespace Veloce.Uci;

public static class Program
{
    private static readonly HashSet<string> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        "uci", "debug", "setoption", "isready", "ucinewgame", "position", "go", "ponderhit", "bench", "stop", "quit",
    };

    public static async Task Main(string[] args)
    {
        var engine = new VeloceEngine();
        var output = new UciWriter(Console.Out);

        if (args.Length > 0 && args[0].Equals("bench", StringComparison.OrdinalIgnoreCase))
        {
            BenchCommand.Handle(engine, output, args);
            output.Flush();
            return;
        }

        var session = new SearchSession(output, engine);

        while (true)
        {
            var line = Console.ReadLine() ?? "quit";
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var commandIndex = Array.FindIndex(tokens, Commands.Contains);
            if (commandIndex < 0) continue;

            var parts = tokens[commandIndex..];
            var command = parts[0].ToLowerInvariant();

            try
            {
                switch (command)
                {
                    case "uci":
                        output.WriteLine("id name Veloce");
                        output.WriteLine("id author Kyle Hickman");
                        output.WriteLine($"option name Threads type spin default 1 min 1 max {VeloceEngine.MaximumThreadCount}");
                        output.WriteLine("option name Hash type spin default 16 min 1 max 1024");
                        output.WriteLine("option name Clear Hash type button");
                        output.WriteLine("option name MultiPV type spin default 1 min 1 max 1");
                        output.WriteLine("option name UCI_AnalyseMode type check default false");
                        output.WriteLine("option name Ponder type check default false");
                        output.WriteLine("uciok");
                        break;

                    case "setoption":
                        await session.StopAsync();
                        SetOptionCommand.Handle(engine, parts);
                        break;

                    case "isready":
                        output.WriteLine("readyok");
                        break;

                    case "ucinewgame":
                        await session.StopAsync();
                        engine.NewGame();
                        break;

                    case "position":
                        await session.StopAsync();
                        PositionCommand.Handle(engine, output, parts);
                        break;

                    case "go":
                        await GoCommand.HandleAsync(engine, session, output, parts);
                        break;

                    case "ponderhit":
                        {
                            var pendingSettings = session.PendingPonderSettings;
                            if (pendingSettings is not null)
                            {
                                session.PendingPonderSettings = null;
                                await session.StopAsync(emitBestMove: false);
                                await session.StartAsync((cancellationToken, searchInfo) => engine.FindBestMove(pendingSettings, searchInfo, cancellationToken));
                            }
                        }

                        break;

                    case "bench":
                        await session.StopAsync();
                        BenchCommand.Handle(engine, output, parts);
                        break;

                    case "stop":
                        await session.StopAsync();
                        break;

                    case "quit":
                        await session.StopAsync();
                        return;
                }
            }
            catch (Exception exception)
            {
                output.WriteLine(UciFormatting.FormatInfoString(exception.Message));
            }

            output.Flush();
        }
    }
}
