using System.Reflection;
using Veloce.Engine;
using Veloce.Uci.Commands;

namespace Veloce.Uci;

public static class Program
{
    private const string WarmUpPosition = "position fen r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";
    private static readonly string[][] WarmUpSearches = [["go", "depth", "5"], ["go", "movetime", "300"]];

    private static readonly Func<string[], ValueTask> Ignore = _ => ValueTask.CompletedTask;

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
        var running = true;
        var commands = Commands(engine, session, output, options, quit: () => running = false);

        while (running)
        {
            var line = Console.ReadLine() ?? "quit";
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var commandIndex = Array.FindIndex(tokens, commands.ContainsKey);
            if (commandIndex < 0) continue;

            var parts = tokens[commandIndex..];

            try
            {
                await commands[parts[0]](parts);
            }
            catch (Exception exception)
            {
                output.WriteLine(UciFormatting.FormatInfoString(exception.Message));
            }

            output.Flush();
        }
    }

    private static Dictionary<string, Func<string[], ValueTask>> Commands(
        VeloceEngine engine,
        SearchSession session,
        UciWriter output,
        UciOptions options,
        Action quit)
    {
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["uci"] = Now(_ => WriteIdentity(output)),
            ["debug"] = Ignore,
            ["register"] = Ignore,
            ["setoption"] = AfterStop(parts => SetOptionCommand.Handle(options, output, parts)),
            ["isready"] = Now(_ => output.WriteLine("readyok")),
            ["ucinewgame"] = AfterStop(_ => engine.NewGame()),
            ["position"] = AfterStop(parts => PositionCommand.Handle(engine, output, parts)),
            ["go"] = parts => GoCommand.HandleAsync(engine, session, output, options.MoveOverheadMilliseconds, options.MultiPv, parts),
            ["ponderhit"] = _ => session.PonderHitAsync(),
            ["bench"] = AfterStop(parts => BenchCommand.Handle(output, parts)),
            ["eval"] = Now(_ => output.WriteLine($"nnue {engine.Evaluate()}")),
            ["d"] = Now(_ => WriteBoard(engine, output)),
            ["stop"] = _ => session.StopAsync(),
            ["quit"] = AfterStop(_ => quit()),
        };

        Func<string[], ValueTask> AfterStop(Action<string[]> action)
        {
            return async parts =>
            {
                await session.StopAsync();
                action(parts);
            };
        }
    }

    private static Func<string[], ValueTask> Now(Action<string[]> action)
    {
        return parts =>
        {
            action(parts);
            return ValueTask.CompletedTask;
        };
    }

    private static void WriteIdentity(UciWriter output)
    {
        output.WriteLine($"id name Veloce {EngineVersion}");
        output.WriteLine("id author Kyle Hickman");
        foreach (var declaration in UciOptions.Declarations)
        {
            output.WriteLine(declaration);
        }

        output.WriteLine("uciok");
    }

    private static void WriteBoard(VeloceEngine engine, UciWriter output)
    {
        var (board, fen) = engine.Display();
        output.WriteLine(board.TrimEnd());
        output.WriteLine($"Fen: {fen}");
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

        await session.StopAsync();
    }
}
