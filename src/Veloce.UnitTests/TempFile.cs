namespace Veloce.UnitTests;

internal sealed class TempFile : IDisposable
{
    public TempFile(byte[] contents)
    {
        File.WriteAllBytes(Path, contents);
    }

    public string Path { get; } = System.IO.Path.GetTempFileName();

    public void Dispose()
    {
        File.Delete(Path);
    }
}
