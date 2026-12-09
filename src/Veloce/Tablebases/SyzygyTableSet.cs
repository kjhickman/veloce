namespace Veloce.Tablebases;

internal sealed class SyzygyTableSet(SyzygyMaterial material, string wdlPath, string? dtzPath) : IDisposable
{
    private readonly Lazy<WdlTable?> _wdl = new(
        () => WdlTable.TryOpen(wdlPath, material),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly Lazy<DtzTable?>? _dtz = dtzPath is null
        ? null
        : new Lazy<DtzTable?>(() => DtzTable.TryOpen(dtzPath, material), LazyThreadSafetyMode.ExecutionAndPublication);

    public bool HasDtz => _dtz is not null;

    public WdlTable? Wdl => _wdl.Value;

    public DtzTable? Dtz => _dtz?.Value;

    public void Dispose()
    {
        if (_wdl.IsValueCreated)
        {
            _wdl.Value?.Dispose();
        }

        if (_dtz is { IsValueCreated: true })
        {
            _dtz.Value?.Dispose();
        }
    }
}
