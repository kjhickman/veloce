---
name: profiling
description: Use when finding where Veloce spends CPU time during search, before or while making a pure speed change: tracing the bench workload with dotnet-trace and analyzing the .nettrace file with pvanalyze.
---

# Profiling

Profile the `bench` workload, fix what the profile shows, and confirm the fix with `just bench-speed`. Use your own knowledge of the tools. This file lists what is installed and what behaves differently in this repo.

## Tools

- `just profile` publishes the candidate, runs `Veloce.Uci bench` under `dotnet-trace`, prints the top methods by exclusive time, and prints the trace path under `artifacts/profiles/`. `just profile <depth>` changes the bench depth.
- `dotnet-trace` and `pvanalyze` are not installed. Run them with `dnx dotnet-trace@10.0.750501 --yes -- <args>` and `dnx pvanalyze@0.0.1 --yes -- <args>`. The first run downloads the package.
- `pvanalyze calltree <trace> --caller-callee <method>` shows who calls a hot method and where its time goes. Add `--format json` for output you can parse. Run `pvanalyze --help` for the other commands.
- `bench` runs in one process, so `dotnet-trace collect -- <engine> bench` traces the search itself. There is no child process to miss.

## Pitfalls

- On macOS, EventPipe also samples blocked threads, so a method's percentage of the whole trace understates its share of the search. Rank methods against each other. `pvanalyze` percentages are of the whole trace and run lower than the `topN` report.
- Much of the hot code is ChessLite, such as `MoveGeneration.Generate`. Before you optimize inside ChessLite, check whether Veloce calls it more often than it needs to. For example, a draw or outcome check can generate every legal move.
- A profile shows where time goes, not whether a change helped. Confirm with `just bench-speed`. A pure speed change keeps the bench node count unchanged. If the count changes, the change altered the search and needs an SPRT.
- Faster is not stronger by itself. Only SPRT decides strength.
