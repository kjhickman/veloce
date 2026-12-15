---
name: profiling
description: Use when finding where Veloce spends CPU time during search, before or while making a pure speed change: tracing the bench workload with EventPipe and analyzing the .nettrace file with dotnet-trace report and pvanalyze.
---

# Profiling

Profile the `bench` workload, fix what the profile shows, and confirm the fix with `just bench-speed`. Use your own knowledge of the tools. This file lists what is installed and what behaves differently in this repo.

## Tools

- `just profile` prints a launch plan, publishes the candidate, runs `Veloce.Uci bench 12` from process start with EventPipe environment variables, prints the NNUE kernel, saves the trace under `artifacts/profiles/<timestamp>-<label>-<kernel>.nettrace` (`local` or the remote machine type), prints the top 25 methods by exclusive time via `dotnet-trace report`, and prints the trace path. `just profile <depth>` changes the bench depth (default 12 so warm, JIT-optimized search dominates the trace).
- Add `--remote` (`just profile --remote` or `just profile <depth> --remote`) to trace on the SPRT hardware. The runner prints the launch plan and worst-case cost (30-minute default lease) before publishing and leasing, runs the self-contained engine over SSH with EventPipe environment variables (the remote machine needs no .NET SDK or `dotnet-trace`), downloads the `.nettrace` before releasing the lease, and runs `dotnet-trace report` locally after release.
- `dotnet-trace` and `pvanalyze` are not installed. Run them with `dnx dotnet-trace@10.0.750501 --yes -- <args>` and `dnx pvanalyze@0.0.1 --yes -- <args>`. The first run downloads the package. `dotnet-trace` is only used for `report`; trace collection uses EventPipe environment variables directly.
- `pvanalyze calltree <trace> --caller-callee <method>` shows who calls a hot method and where its time goes. Add `--format json` for output you can parse. Run `pvanalyze --help` for the other commands.
- `bench` runs in one process with EventPipe sampling enabled from process start, so the trace captures the search itself with no child process to miss.

## Pitfalls

- On macOS, EventPipe also samples blocked threads, so a method's percentage of the whole trace understates its share of the search. Rank methods against each other. `pvanalyze` percentages are of the whole trace and run lower than the `topN` report.
- Much of the hot code is ChessLite, such as `MoveGeneration.Generate`. Before you optimize inside ChessLite, check whether Veloce calls it more often than it needs to. For example, a draw or outcome check can generate every legal move.
- A profile shows where time goes, not whether a change helped. Confirm with `just bench-speed`. A pure speed change keeps the bench node count unchanged. If the count changes, the change altered the search and needs an SPRT.
- Faster is not stronger by itself. Only SPRT decides strength.
