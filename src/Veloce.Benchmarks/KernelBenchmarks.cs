using BenchmarkDotNet.Attributes;

namespace Veloce.Benchmarks;

public class KernelBenchmarks<TKernel>
    where TKernel : struct, IKernelTarget
{
    private KernelWorkload _workload = null!;

    [GlobalSetup]
    public void GlobalSetup() => _workload = new KernelWorkload();

    [Benchmark]
    public long ScreluDot() => TKernel.ScreluDot(_workload);

    [Benchmark]
    public void SubAdd() => TKernel.SubAdd(_workload);

    [Benchmark]
    public void SubSubAdd() => TKernel.SubSubAdd(_workload);

    [Benchmark]
    public void SubSubAddAdd() => TKernel.SubSubAddAdd(_workload);

    [Benchmark]
    public void UpdateRowsSmallDiff() => TKernel.UpdateRows(_workload, _workload.SmallDiffRemoved, _workload.SmallDiffAdded);

    [Benchmark]
    public void UpdateRowsFullRebuild() => TKernel.UpdateRows(_workload, _workload.FullRebuildRemoved, _workload.FullRebuildAdded);
}
