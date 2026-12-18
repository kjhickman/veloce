#!/usr/bin/env dotnet
#:include Shell.cs

string[] sharedThreadState =
[
    "src/Veloce/Search/LazySmpSearch.cs",
    "src/Veloce/Search/SearchDeadline.cs",
    "src/Veloce/Search/Transposition/",
];

var candidate = Shell.Bench("candidate");
var baseline = Shell.Bench("baseline");
var tune = Shell.Bench("tune", Shell.TuneOptions);
if (tune != candidate)
    Shell.Fail<long>($"tuning build at its defaults benches {tune} nodes, the standard build {candidate}: they must match");

Console.WriteLine("nps is information only. Compare it only when bench is unchanged.");
if (candidate == baseline)
{
    Console.WriteLine($"bench unchanged ({candidate}): bench searches to a fixed depth, so a change that acts only deeper still needs an SPRT");
}
else
{
    Console.WriteLine($"bench changed ({baseline} -> {candidate}): functional change, run SPRT");
    Console.WriteLine("  meant to gain: just sprt --remote --dirty");
    Console.WriteLine("  not meant to gain: just sprt --remote --dirty --mode nonreg");
}

var changed = GitLines("diff", "--name-only", "baseline").Concat(GitLines("ls-files", "--others", "--exclude-standard"));
var shared = changed.Where(path => sharedThreadState.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal))).Distinct().ToArray();
if (shared.Length > 0)
{
    Console.WriteLine($"touches shared thread state ({string.Join(", ", shared)}): also run the 4-thread checks in docs/multi-threaded.md");
    if (candidate != baseline)
    {
        Console.WriteLine("  4 threads, meant to gain: just sprt --remote --dirty --engine-threads 4");
        Console.WriteLine("  4 threads, not meant to gain: just sprt --remote --dirty --mode nonreg --engine-threads 4");
    }
}

static string[] GitLines(params string[] arguments) =>
    Shell.Run("git", ["-C", Shell.Root, .. arguments]).Split('\n', StringSplitOptions.RemoveEmptyEntries);
