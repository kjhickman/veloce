using Veloce.Engine;

namespace Veloce.Uci.Commands;

internal static class BenchCommand
{
    public static void Handle(VeloceEngine engine, UciWriter output, string[] commandParts)
    {
        var depth = commandParts.Length > 1 && int.TryParse(commandParts[1], out var parsedDepth)
            ? parsedDepth
            : VeloceEngine.DefaultBenchDepth;

        var result = engine.Bench(depth);
        output.WriteLine($"Bench: {result.Nodes} nodes {result.Nps} nps");
    }
}
