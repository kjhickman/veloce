# Agent Instructions

Veloce is a UCI chess engine written in C#. Work on it happens in small search and evaluation changes. Each change is measured with a fastchess SPRT against the `baseline` branch, which holds the last accepted engine.

## Map

- `src/Veloce`: the engine. `Search/` has the search, move ordering, Lazy SMP and transposition table, `Evaluation/Nnue/` has the network and SIMD kernels, and `Engine/` has the public API.
- `src/Veloce.Uci`: the UCI executable, including the `bench` command. `just uci 'position startpos' 'go depth 12'` drives it and waits for each reply.
- `src/Veloce.Runner`: runs SPRTs, fixed-length matches, Elo gauntlets, SPSA tunes, speed comparisons and profiles, locally or on a leased remote machine. `just status` reports the progress of the newest run, or of a run ID you pass. `Providers/` has the remote provider, which is AWS EC2 today.
- `src/Veloce.Benchmarks`: BenchmarkDotNet microbenchmarks and JIT disassembly for the NNUE kernels and `AccumulatorStack`. Run with `just microbench`.
- `src/Veloce.UnitTests` and `src/Veloce.Runner.UnitTests`: tests for the engine and the runner.
- `scripts/`: the C# file-based apps behind the `just` recipes. Run `just` to list them.
- `tools/nnue/`: network training with bullet. `tools/runner/`: the remote runner image and the gauntlet opponents.

Board representation, move generation and the Syzygy prober come from the ChessLite NuGet package. The reader and writer of UCI lines come from ChessLite.Uci. We also maintain both packages. Read their API and source at the pinned version with dotnet-inspect, for example `dnx dotnet-inspect -y -- type Position --project src/Veloce/Veloce.csproj -S Source`. If a ChessLite change would make Veloce simpler or faster, such as a missing query, an allocation-free overload or a cheaper check, tell the user. Don't work around a ChessLite gap silently.

## Verify a change

1. Run `dotnet test` and `just compliance` for every code change.
2. Run `just bench-check`. The bench node count is a fingerprint of search behavior.
   - Bench unchanged: nothing else to run. Bench searches to a fixed depth, so a change that acts only deeper still needs an SPRT.
   - Bench changed and the change is meant to gain strength: run `just sprt --remote --dirty`.
   - Bench changed and the change is not meant to gain, such as a refactor, simplification or dependency bump: run `just sprt --remote --dirty --mode nonreg`.
3. Report the results. If you didn't run a required SPRT, say why.

The tests run on Microsoft.Testing.Platform with TUnit. To run some of them, pass a quoted tree filter shaped `/<assembly>/<namespace>/<class>/<test>`, with `*` as a wildcard: `dotnet test --treenode-filter '/*/*/GoCommandTests/*'`. Join classes with `'/*/*/(GoCommandTests)|(UciProcessTests)/*'`. VSTest's `--filter` isn't supported and runs zero tests. Exit code 8 means the filter matched no tests.

Run SPRTs with `--remote` and use the same target for the dirty and committed runs, because remote and local decisions don't share reuse. If a remote run fails on credentials, quota or a missing image, tell the user instead of running locally.

Only SPRT decides strength. Bench nodes and nps never pass or fail a change. `H1 accepted` means the candidate is stronger, or not weaker for non-regression. `H0 accepted` means the candidate is not accepted.

If a change touches state shared between search threads (transposition table, `LazySmpSearch`, anything static) or is meant to improve multi-threaded speed, it also needs the 4-thread checks in `docs/multi-threaded.md`.

## Rules

- Don't add code comments without the user's consent. Put the reason in a name, a test or the commit subject instead.
- For a search or evaluation change, add at least one focused test when a simple position can express the behavior.
- Commit messages are a Conventional Commits subject line only, for example `fix: deterministic zobrist keys`. Aim for 50 characters, 72 at most. No body.
- Merge pull requests with a rebase merge, not a squash merge.

## Further docs

Before starting a task, decide which of these apply and read them:

- `docs/sprt.md`: SPRT and fixed-length match recipes, match settings, result reuse, and checking evidence.
- `docs/bench.md`: the bench fingerprint and measuring a pure speed change.
- `docs/nnue.md`: training, checking, and shipping an NNUE net.
- `docs/multi-threaded.md`: speed and strength checks at 4 threads.
- `docs/gauntlet.md`: estimating Elo against CCRL Blitz opponents.
- `docs/spsa.md`: tuning the search parameters with SPSA, resuming a tune, and choosing the learning rate.
- `docs/remote.md`: running matches on a remote machine, the runner image, cleanup, and the current provider (AWS EC2).
- `.agents/skills/profiling/SKILL.md`: finding where search spends CPU time.
- `tools/ccrl-bench/README.md`: calibrating an EC2 instance type for gauntlets.
