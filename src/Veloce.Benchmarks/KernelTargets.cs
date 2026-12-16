using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using ChessLite.State;
using Veloce.Evaluation.Nnue;
using Nnue = Veloce.Evaluation.Nnue;

namespace Veloce.Benchmarks;

public interface IKernelTarget
{
    internal static abstract long ScreluDot(KernelWorkload workload);

    internal static abstract void SubAdd(KernelWorkload workload);

    internal static abstract void SubSubAdd(KernelWorkload workload);

    internal static abstract void SubSubAddAdd(KernelWorkload workload);

    internal static abstract void UpdateRows(KernelWorkload workload, ReadOnlySpan<int> removed, ReadOnlySpan<int> added);

    internal static abstract object CreateStack(Network network, int capacity, Position root);

    internal static abstract int ApplyAndEvaluate(object stack, ReadOnlySpan<MoveStep> steps);
}

internal static class KernelOps<TKernel>
    where TKernel : IKernel
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ScreluDot(KernelWorkload workload) =>
        TKernel.ScreluDot(workload.Hidden, workload.ScreluWeights);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SubAdd(KernelWorkload workload) =>
        TKernel.SubAdd(in workload.Source, ref workload.Target, workload.QuietRemoved, workload.QuietAdded);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SubSubAdd(KernelWorkload workload) =>
        TKernel.SubSubAdd(
            in workload.Source,
            ref workload.Target,
            workload.CaptureRemoved0,
            workload.CaptureRemoved1,
            workload.CaptureAdded);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SubSubAddAdd(KernelWorkload workload) =>
        TKernel.SubSubAddAdd(
            in workload.Source,
            ref workload.Target,
            workload.CastleRemoved0,
            workload.CastleRemoved1,
            workload.CastleAdded0,
            workload.CastleAdded1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void UpdateRows(KernelWorkload workload, ReadOnlySpan<int> removed, ReadOnlySpan<int> added) =>
        TKernel.UpdateRows(ref workload.Layer, workload.FeatureWeights, removed, added);

    public static AccumulatorStack<TKernel> CreateStack(Network network, int capacity, Position root)
    {
        var stack = new AccumulatorStack<TKernel>(network, capacity);
        stack.Refresh(root);
        return stack;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ApplyAndEvaluate(object stack, ReadOnlySpan<MoveStep> steps)
    {
        var typed = (AccumulatorStack<TKernel>)stack;
        var sum = 0;
        for (var ply = 0; ply < steps.Length; ply++)
        {
            ref readonly var step = ref steps[ply];
            typed.Apply(ply, step.Delta, step.After);
            sum += typed.Evaluate(ply + 1, step.After);
        }

        return sum;
    }
}

public readonly struct ScalarKernel : IKernelTarget
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long IKernelTarget.ScreluDot(KernelWorkload workload) => KernelOps<Nnue.ScalarKernel>.ScreluDot(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubAdd(KernelWorkload workload) => KernelOps<Nnue.ScalarKernel>.SubAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubSubAdd(KernelWorkload workload) => KernelOps<Nnue.ScalarKernel>.SubSubAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubSubAddAdd(KernelWorkload workload) => KernelOps<Nnue.ScalarKernel>.SubSubAddAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.UpdateRows(KernelWorkload workload, ReadOnlySpan<int> removed, ReadOnlySpan<int> added) =>
        KernelOps<Nnue.ScalarKernel>.UpdateRows(workload, removed, added);

    static object IKernelTarget.CreateStack(Network network, int capacity, Position root) =>
        KernelOps<Nnue.ScalarKernel>.CreateStack(network, capacity, root);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int IKernelTarget.ApplyAndEvaluate(object stack, ReadOnlySpan<MoveStep> steps) =>
        KernelOps<Nnue.ScalarKernel>.ApplyAndEvaluate(stack, steps);
}

public readonly struct Vector128Kernel : IKernelTarget
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long IKernelTarget.ScreluDot(KernelWorkload workload) => KernelOps<Nnue.Vector128Kernel>.ScreluDot(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubAdd(KernelWorkload workload) => KernelOps<Nnue.Vector128Kernel>.SubAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubSubAdd(KernelWorkload workload) => KernelOps<Nnue.Vector128Kernel>.SubSubAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubSubAddAdd(KernelWorkload workload) => KernelOps<Nnue.Vector128Kernel>.SubSubAddAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.UpdateRows(KernelWorkload workload, ReadOnlySpan<int> removed, ReadOnlySpan<int> added) =>
        KernelOps<Nnue.Vector128Kernel>.UpdateRows(workload, removed, added);

    static object IKernelTarget.CreateStack(Network network, int capacity, Position root) =>
        KernelOps<Nnue.Vector128Kernel>.CreateStack(network, capacity, root);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int IKernelTarget.ApplyAndEvaluate(object stack, ReadOnlySpan<MoveStep> steps) =>
        KernelOps<Nnue.Vector128Kernel>.ApplyAndEvaluate(stack, steps);
}

public readonly struct Vector256Kernel : IKernelTarget
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long IKernelTarget.ScreluDot(KernelWorkload workload) => KernelOps<Nnue.Vector256Kernel>.ScreluDot(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubAdd(KernelWorkload workload) => KernelOps<Nnue.Vector256Kernel>.SubAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubSubAdd(KernelWorkload workload) => KernelOps<Nnue.Vector256Kernel>.SubSubAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubSubAddAdd(KernelWorkload workload) => KernelOps<Nnue.Vector256Kernel>.SubSubAddAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.UpdateRows(KernelWorkload workload, ReadOnlySpan<int> removed, ReadOnlySpan<int> added) =>
        KernelOps<Nnue.Vector256Kernel>.UpdateRows(workload, removed, added);

    static object IKernelTarget.CreateStack(Network network, int capacity, Position root) =>
        KernelOps<Nnue.Vector256Kernel>.CreateStack(network, capacity, root);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int IKernelTarget.ApplyAndEvaluate(object stack, ReadOnlySpan<MoveStep> steps) =>
        KernelOps<Nnue.Vector256Kernel>.ApplyAndEvaluate(stack, steps);
}

public readonly struct Vector512Kernel : IKernelTarget
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long IKernelTarget.ScreluDot(KernelWorkload workload) => KernelOps<Nnue.Vector512Kernel>.ScreluDot(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubAdd(KernelWorkload workload) => KernelOps<Nnue.Vector512Kernel>.SubAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubSubAdd(KernelWorkload workload) => KernelOps<Nnue.Vector512Kernel>.SubSubAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.SubSubAddAdd(KernelWorkload workload) => KernelOps<Nnue.Vector512Kernel>.SubSubAddAdd(workload);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void IKernelTarget.UpdateRows(KernelWorkload workload, ReadOnlySpan<int> removed, ReadOnlySpan<int> added) =>
        KernelOps<Nnue.Vector512Kernel>.UpdateRows(workload, removed, added);

    static object IKernelTarget.CreateStack(Network network, int capacity, Position root) =>
        KernelOps<Nnue.Vector512Kernel>.CreateStack(network, capacity, root);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int IKernelTarget.ApplyAndEvaluate(object stack, ReadOnlySpan<MoveStep> steps) =>
        KernelOps<Nnue.Vector512Kernel>.ApplyAndEvaluate(stack, steps);
}

internal static class SupportedKernels
{
    public static Type[] All =>
    [
        typeof(ScalarKernel),
        .. Vector128.IsHardwareAccelerated ? [typeof(Vector128Kernel)] : Array.Empty<Type>(),
        .. Vector256.IsHardwareAccelerated ? [typeof(Vector256Kernel)] : Array.Empty<Type>(),
        .. Vector512.IsHardwareAccelerated ? [typeof(Vector512Kernel)] : Array.Empty<Type>(),
    ];

    public static Type[] For(params Type[] openBenchmarkTypes) =>
        [.. openBenchmarkTypes.SelectMany(open => All.Select(kernel => open.MakeGenericType(kernel)))];
}
