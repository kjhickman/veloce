#!/usr/bin/env dotnet
#:include Shell.cs

const int Top = 25;
const string DotnetTrace = "dotnet-trace@10.0.750501";

var engine = Shell.Publish("candidate");

var profiles = Directory.CreateDirectory(Path.Combine(Shell.Root, "artifacts", "profiles")).FullName;
var trace = Path.Combine(profiles, $"{DateTime.Now:yyyyMMdd-HHmmss}.nettrace");
Shell.Stream("dotnet", ["tool", "exec", DotnetTrace, "--yes", "--", "collect", "-o", trace, "--", engine, "bench", .. args]);
Shell.Stream("dotnet", "tool", "exec", DotnetTrace, "--yes", "--", "report", trace, "topN", "-n", $"{Top}");
Console.WriteLine($"trace: {trace}");
