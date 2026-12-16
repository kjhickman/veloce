using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Running;
using Veloce.Benchmarks;

var benchmarkTypes = SupportedKernels.For(
    typeof(KernelBenchmarks<>),
    typeof(AccumulatorStackBenchmarks<>));

var config = ManualConfig
    .Create(DefaultConfig.Instance)
    .AddDiagnoser(MemoryDiagnoser.Default)
    .AddDiagnoser(new DisassemblyDiagnoser(new DisassemblyDiagnoserConfig(
        maxDepth: 3,
        printSource: true,
        exportCombinedDisassemblyReport: true)))
    .AddExporter(JsonExporter.Full)
    .WithArtifactsPath(FindArtifactsPath())
    .WithOptions(ConfigOptions.JoinSummary);

BenchmarkSwitcher
    .FromTypes(benchmarkTypes)
    .Run(NormalizeArguments(args), config);

static string[] NormalizeArguments(string[] args)
{
    if (args.Length == 0)
    {
        return ["--filter", "*"];
    }

    if (!args[0].StartsWith('-'))
    {
        return ["--filter", NormalizeFilter(args[0]), .. args[1..]];
    }

    if (HasExplicitSelection(args))
    {
        return args;
    }

    return [.. args, "--filter", "*"];
}

static string NormalizeFilter(string filter) =>
    filter.Contains('*') || filter.Contains('.') ? filter : $"*{filter}*";

static bool HasExplicitSelection(string[] args)
{
    foreach (var arg in args)
    {
        if (arg is "--filter" or "-f" or "--list" or "--help" or "-h" or "--info" or "--allCategories" or "--anyCategories")
        {
            return true;
        }
    }

    return false;
}

static string FindArtifactsPath()
{
    var directory = new DirectoryInfo(Environment.CurrentDirectory);
    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "Veloce.slnx")))
        {
            return Path.Combine(directory.FullName, "artifacts", "benchmarks");
        }

        directory = directory.Parent;
    }

    return Path.Combine(Environment.CurrentDirectory, "artifacts", "benchmarks");
}
