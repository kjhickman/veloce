using Veloce.Engine;
using Veloce.Uci;

namespace Veloce.UnitTests;

internal static class TestCommands
{
    public static async Task<string[]> Handle(string line, VeloceEngine engine, UciOptions? options = null)
    {
        using var transcript = new StringWriter();
        var output = new UciWriter(transcript);
        await Program.HandleAsync(line, engine, new SearchSession(output, engine), output, options ?? new UciOptions(engine));
        return transcript.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }
}
