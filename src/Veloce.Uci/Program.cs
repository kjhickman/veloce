using System.Reflection;
using Veloce.Engine;
using Veloce.Uci.Commands;

namespace Veloce.Uci;

public static class Program
{
    private static readonly HashSet<string> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        "uci", "debug", "setoption", "isready", "ucinewgame", "position", "go", "ponderhit", "bench", "eval", "d", "stop", "quit",
    };

    private const string WarmUpPosition = "position fen r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";
    private static readonly string[][] WarmUpSearches = [["go", "depth", "5"], ["go", "movetime", "300"]];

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
            BenchCommand.Handle(output, args);
            output.Flush();
            return;
        }

        WarmUpAsync().GetAwaiter().GetResult();

        var session = new SearchSession(output, engine);
        var options = new UciOptions(engine);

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
                        foreach (var declaration in UciOptions.Declarations)
                        {
                            output.WriteLine(declaration);
                        }

                        output.WriteLine("uciok");
                        break;

                    case "setoption":
                        await session.StopAsync();
                        SetOptionCommand.Handle(options, output, parts);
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
                        await GoCommand.HandleAsync(engine, session, output, options.MoveOverheadMilliseconds, options.MultiPv, parts);
                        break;

                    case "ponderhit":
                        {
                            if (session.PendingPonderHit is { } ponderHit)
                            {
                                session.PendingPonderHit = null;
                                await session.StopAsync(emitBestMove: false);
                                await session.StartAsync(ponderHit.Limits, ponderHit.WaitForStop);
                            }
                        }

                        break;

                    case "bench":
                        await session.StopAsync();
                        BenchCommand.Handle(output, parts);
                        break;

                    case "eval":
                        output.WriteLine($"nnue {engine.Evaluate()}");
                        break;

                    case "d":
                        {
                            var (board, fen) = engine.Display();
                            output.WriteLine(board.TrimEnd());
                            output.WriteLine($"Fen: {fen}");
                        }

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

    private static async Task WarmUpAsync()
    {
        var engine = new VeloceEngine();
        var output = new UciWriter(TextWriter.Null);
        var session = new SearchSession(output, engine);
        PositionCommand.Handle(engine, output, WarmUpPosition.Split(' '));
        foreach (var go in WarmUpSearches)
        {
            await GoCommand.HandleAsync(engine, session, output, moveOverheadMilliseconds: 0, multiPv: 1, go);
            await session.WaitForSearchAsync();
        }
    }
}
