namespace Veloce.Uci;

internal sealed class UciWriter(TextWriter writer)
{
    private readonly Lock _lock = new();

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
