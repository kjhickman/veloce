#!/usr/bin/env dotnet
#:include Shell.cs

const int Top = 25;

var engine = Shell.Publish("candidate");
Shell.Run("dotnet", "tool", "restore", "--tool-manifest", Path.Combine(Shell.Root, "dotnet-tools.json"));

var profiles = Directory.CreateDirectory(Path.Combine(Shell.Root, "artifacts", "profiles")).FullName;
var trace = Path.Combine(profiles, $"{DateTime.Now:yyyyMMdd-HHmmss}.nettrace");
Shell.Stream("dotnet", ["tool", "run", "dotnet-trace", "--", "collect", "-o", trace, "--", engine, "bench", .. args]);
Shell.Stream("dotnet", "tool", "run", "dotnet-trace", "--", "report", trace, "topN", "-n", $"{Top}");
Console.WriteLine($"trace: {trace}");
