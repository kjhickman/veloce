using System.Reflection;
using ChessLite.Uci;
using Veloce.Engine;
using Veloce.Uci.Commands;

namespace Veloce.Uci;

internal static class Program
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
        var output = new UciWriter(Console.Out);

        if (args.Length > 0 && args[0].Equals("bench", StringComparison.OrdinalIgnoreCase))
        {
            BenchCommand.Handle(output, args);
            output.Flush();
            return;
        }

        var engine = new VeloceEngine();
        await WarmUpAsync();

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
                output.Write(new UciMessage.Info { Text = exception.Message });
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
            ["uci"] = Now(_ => WriteIdentity(output, options)),
            ["debug"] = Ignore,
            ["register"] = Ignore,
            ["setoption"] = AfterStop(parts => SetOptionCommand.Handle(options, output, parts)),
            ["isready"] = Now(_ => output.Write(new UciMessage.ReadyOk())),
            ["ucinewgame"] = AfterStop(_ => engine.NewGame()),
            ["position"] = AfterStop(parts => PositionCommand.Handle(engine, output, parts)),
            ["go"] = parts => GoCommand.HandleAsync(engine, session, output, options, parts),
            ["ponderhit"] = Now(_ => session.PonderHit()),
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

    private static void WriteIdentity(UciWriter output, UciOptions options)
    {
        output.Write(new UciMessage.IdName($"Veloce {EngineVersion}"));
        output.Write(new UciMessage.IdAuthor("Kyle Hickman"));
        foreach (var declaration in options.Declarations)
        {
            output.Write(declaration);
        }

        output.Write(new UciMessage.UciOk());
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
        var options = new UciOptions(engine);
        PositionCommand.Handle(engine, output, WarmUpPosition.Split(' '));
        foreach (var go in WarmUpSearches)
        {
            await GoCommand.HandleAsync(engine, session, output, options, go);
            await session.WaitForSearchAsync();
        }

        await session.StopAsync();
    }
}
