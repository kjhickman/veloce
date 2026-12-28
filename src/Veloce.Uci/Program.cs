using System.Reflection;
using ChessLite.Uci;
using Veloce.Engine;
using Veloce.Uci.Commands;

namespace Veloce.Uci;

internal static class Program
{
    private static readonly string[] WarmUpCommands =
    [
        "position fen r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1",
        "go depth 5",
        "go movetime 300",
    ];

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

        while (running)
        {
            var line = Console.ReadLine() ?? "quit";

            try
            {
                running = await HandleAsync(line, engine, session, output, options);
            }
            catch (Exception exception)
            {
                output.Write(new UciMessage.Info { Text = exception.Message });
            }

            output.Flush();
        }
    }

    internal static async ValueTask<bool> HandleAsync(string line, VeloceEngine engine, SearchSession session, UciWriter output, UciOptions options)
    {
        switch (line.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            case ["bench", ..] and var words:
                await session.StopAsync();
                BenchCommand.Handle(output, words);
                return true;
            case ["eval", ..]:
                output.WriteLine($"nnue {engine.Evaluate()}");
                return true;
            case ["d", ..]:
                WriteBoard(engine, output);
                return true;
        }

        if (!UciCommand.TryParse(line, out var command))
        {
            return true;
        }

        string? problem = null;
        switch (command)
        {
            case UciCommand.Uci:
                WriteIdentity(output, options);
                break;
            case UciCommand.IsReady:
                output.Write(new UciMessage.ReadyOk());
                break;
            case UciCommand.SetOption(var name, var value):
                await session.StopAsync();
                problem = options.Set(name, value);
                break;
            case UciCommand.NewGame:
                await session.StopAsync();
                engine.NewGame();
                break;
            case UciCommand.Position position:
                await session.StopAsync();
                position.TrySetUp(engine.Game, engine.Chess960, out problem);
                break;
            case UciCommand.Go go:
                await GoCommand.HandleAsync(engine, session, output, options, go);
                break;
            case UciCommand.PonderHit:
                session.PonderHit();
                break;
            case UciCommand.Stop or UciCommand.Quit:
                await session.StopAsync();
                break;
        }

        if (problem is not null)
        {
            output.Write(new UciMessage.Info { Text = problem });
        }

        return command is not UciCommand.Quit;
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
        foreach (var command in WarmUpCommands)
        {
            await HandleAsync(command, engine, session, output, options);
            await session.WaitForSearchAsync();
        }

        await session.StopAsync();
    }
}
