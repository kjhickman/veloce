using BenchmarkDotNet.Attributes;
using Veloce.Evaluation.Nnue;

namespace Veloce.Benchmarks;

public class AccumulatorStackBenchmarks<TKernel>
    where TKernel : struct, IKernelTarget
{
    private object _stack = null!;
    private MoveStep[] _steps = null!;

    [GlobalSetup]
    public void GlobalSetup()
    {
        var (root, steps) = MoveSequence.Build();
        _steps = steps;
        _stack = TKernel.CreateStack(Network.Embedded, steps.Length + 1, root);
    }

    [Benchmark(OperationsPerInvoke = MoveSequence.StepCount)]
    public int ApplyAndEvaluate() => TKernel.ApplyAndEvaluate(_stack, _steps);
}
