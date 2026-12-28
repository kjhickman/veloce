using ChessLite.Uci;

namespace Veloce.Uci;

internal sealed class UciWriter(TextWriter writer)
{
    private readonly Lock _lock = new();

    public void Write(UciMessage message) => WriteLine(message.ToString());

    public void WriteLine(string line)
    {
        lock (_lock)
        {
            writer.WriteLine(line);
        }
    }

    public void Flush()
    {
        lock (_lock)
        {
            writer.Flush();
        }
    }
}
