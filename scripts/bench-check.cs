#!/usr/bin/env dotnet
#:include Shell.cs

var candidate = Shell.Bench("candidate");
var baseline = Shell.Bench("baseline");

Console.WriteLine("nps is information only. Compare it only when bench is unchanged.");
if (candidate == baseline)
{
    Console.WriteLine($"bench unchanged ({candidate}): no functional change, SPRT not needed");
}
else
{
    Console.WriteLine($"bench changed ({baseline} -> {candidate}): functional change, run SPRT");
    Console.WriteLine("  meant to gain: just sprt --remote --dirty");
    Console.WriteLine("  not meant to gain: just sprt --remote --dirty --mode nonreg");
    Console.WriteLine("  touches shared thread state: also the same command with --engine-threads 4");
}
