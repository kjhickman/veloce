using System.Reflection;
using Veloce.Engine;
using Veloce.Uci.Commands;

namespace Veloce.Uci;

public static class Program
{
    private static readonly HashSet<string> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        "uci", "debug", "setoption", "isready", "ucinewgame", "position", "go", "ponderhit", "bench", "stop", "quit",
    };

    private static readonly string EngineVersion = typeof(Program).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion
        .Split('+')[0];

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
                        output.WriteLine($"id name Veloce {EngineVersion}");
                        output.WriteLine("id author Kyle Hickman");
                        foreach (var option in UciOption.All)
                        {
                            output.WriteLine(option.Declaration);
                        }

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
                                await session.StartAsync(pendingSettings);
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
