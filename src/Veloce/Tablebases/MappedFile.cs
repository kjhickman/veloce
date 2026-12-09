using System.IO.MemoryMappedFiles;

namespace Veloce.Tablebases;

internal sealed unsafe class MappedFile : IDisposable
{
    private readonly FileStream _stream;
    private readonly MemoryMappedFile? _file;
    private readonly MemoryMappedViewAccessor? _view;
    private bool _holdsPointer;

    public MappedFile(string path)
    {
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.RandomAccess);
        try
        {
            Length = _stream.Length;
            if (Length == 0)
            {
                throw new InvalidDataException("Empty tablebase file.");
            }

            _file = MemoryMappedFile.CreateFromFile(_stream, mapName: null, capacity: 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
            _view = _file.CreateViewAccessor(offset: 0, size: 0, MemoryMappedFileAccess.Read);

            byte* viewStart = null;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref viewStart);
            _holdsPointer = true;
            Start = viewStart + _view.PointerOffset;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public byte* Start { get; }

    public long Length { get; }

    public void Dispose()
    {
        if (_holdsPointer)
        {
            _holdsPointer = false;
            _view!.SafeMemoryMappedViewHandle.ReleasePointer();
        }

        _view?.Dispose();
        _file?.Dispose();
        _stream.Dispose();
    }
}
