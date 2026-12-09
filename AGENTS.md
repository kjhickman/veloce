# Agent Instructions

## Project Goal

Veloce is a UCI chess engine. The current workflow is designed for small search and evaluation iterations measured against the last accepted baseline with fastchess SPRT.

`Veloce.Runner` runs local and AWS EC2 tournaments. Its integration tests are in `Veloce.Runner.UnitTests`.

## ChessLite

Veloce depends on the ChessLite NuGet package for board representation and move generation. We also maintain ChessLite. If a change or new API in ChessLite would make Veloce simpler or faster, tell the user, for example a missing query, an allocation-free overload, or a cheaper check. Don't work around a ChessLite gap silently.

## Commands

Run fast checks for all code changes:

```bash
just test
just compliance
```

Check whether a change alters search behavior:

```bash
just bench-check
```

For changes meant to gain strength, run a dirty SPRT before committing:

```bash
just sprt-dirty
```

For changes not meant to gain strength, run a dirty non-regression SPRT before committing:

```bash
just sprt-dirty-nonreg
```

For a shorter exploratory run:

```bash
just sprt-dirty-rounds 200
just sprt-dirty-nonreg-rounds 200
```

After committing a candidate, run the reproducible SPRT:

```bash
just sprt
just sprt-nonreg
```

If the committed engine inputs and run settings match a verified decision from a dirty run, the runner reuses that decision. Commit the engine inputs the dirty run tested to get the reuse.

To confirm a borderline result at a longer time control:

```bash
just sprt-tc
just sprt-nonreg-tc 20+0.2
```

Only promote the baseline when explicitly instructed:

```bash
just promote-baseline
```

## Bench

`just bench` searches a fixed set of positions to a fixed depth on 1 thread and prints `Bench: <nodes> nodes <nps> nps`. The node count is a fingerprint of search behavior.

- Run `just bench-check`.
- If bench is unchanged, `just test` and `just compliance` are enough.
- If bench changed and the change is meant to gain strength, run `just sprt-dirty`.
- If bench changed and the change is not meant to gain (simplification, refactor, dependency bump), run `just sprt-dirty-nonreg`.

Bench nodes and nps are never pass or fail signals. Only SPRT decides strength. Compare nps only when the bench node count is unchanged, i.e. for pure speed changes.

For a pure speed change, run `just bench-speed` (or `just bench-speed <runs>`, default 9). Each run sends `bench` to one engine process three times over UCI and times only the third, so the measurement sees JIT-optimized code as games do. It alternates candidate and baseline bench runs and pairs run i of each into the ratio candidate nps / baseline nps. It reports a speedup when the median ratio is at least 1.015 and the candidate is faster in at least 80% of pairs (rounded up), and a slowdown when the median ratio is at most 1/1.015 and the candidate is slower in at least 80% of pairs. Anything else is inconclusive.

## Multi-threaded Changes

Bench, `just bench-speed` and the default SPRT all run 1 thread per engine. Most changes only need those, because single-threaded gains carry over to more threads.

A change also needs multi-threaded tests if it touches state shared between search threads (transposition table, `LazySmpSearch`, anything static or shared) or is meant to improve multi-threaded speed. The standard is 4 threads:

- speed: `just bench-speed-threads` (or `just bench-speed-threads <threads> <runs>`). It alternates candidate and baseline over UCI, searching each bench position for a fixed movetime, and judges the paired aggregate nps ratios with the same speedup, slowdown and inconclusive rule. Nodes differ between runs at more than 1 thread, so it never compares nodes. A higher nps is not a gain by itself: lazy SMP threads can search faster by duplicating work.
- strength: `just sprt-dirty-threads` or `just sprt-dirty-nonreg-threads`, then `just sprt-threads` or `just sprt-nonreg-threads` after committing, in addition to the 1-thread SPRT whenever bench changed.

Concurrency is divided by engine threads, so a 4-thread SPRT on a 6-performance-core Mac plays 1 game at a time. Run 4-thread SPRTs on a machine with more cores.

To find where search time goes before a speed change, run `just profile` and follow `.agents/skills/profiling/SKILL.md`.

## SPRT setup

Use the `just sprt*` recipes for local matches. Use `just sprt-aws` or `just sprt-dirty-aws` to stream a match from an on-demand EC2 instance in `us-east-2`. See `sprt --help` for the default instance type. After HPC quota approval, change `Ec2InstanceType.DefaultName` in `src/Veloce.Runner/Domain/AwsTypes.cs` to `hpc6a.48xlarge` to switch the default without rebuilding the AMI. Calibrate `hpc6a.48xlarge` with `tools/ccrl-bench/README.md` first, or gauntlets without `--tc` fail.

The runner uses these settings:

- The opening book for SPRTs and matches defaults to `UHO_Lichess_4852_v1.epd`, an EPD book with no ply limit. Pass `--book 8moves` for `data/openings/8moves_v3.pgn` at 16 plies, for example `just sprt-dirty --book 8moves`. `src/Veloce.Runner/Domain/OpeningBooks.cs` pins every known book by SHA-256. Gauntlets always use `8moves_v3.pgn`. The first local run downloads the UHO book once into `artifacts/runner/books/` in the main checkout, as it does for any pinned book that is not in `data/openings/`.
- The time control is `5+0.05`. Use `--tc` to override it. The `just sprt-tc` and `just sprt-nonreg-tc` recipes default to `10+0.1`.
- Adjudication uses `-resign movecount=3 score=1000 twosided=true` and `-maxmoves 200`. It does not use `-draw`.
- Default concurrency is the host core count minus one, divided by engine threads and rounded down to at least one. The runner counts performance cores on macOS, physical cores on Windows and EC2, and logical CPUs on local Linux. Use `--concurrency` to override the default. Fastchess must report that it started with the planned concurrency for the runner to accept the evidence.
- Gain SPRT uses `elo0=0 elo1=10 alpha=0.05 beta=0.05 model=normalized`. Tighten the bounds to `[0, 5]` once gains get small.
- Non-regression SPRT uses `elo0=-10 elo1=0 alpha=0.05 beta=0.05 model=normalized`.

A run fails if fastchess fails, if any game ends by illegal move, abandonment, stall, or disconnect, or if either engine produces an `Illegal PV move` warning. In SPRT and fixed-length matches, a time loss also fails the run. In gauntlets, a time loss is a game result that Ordo counts, so it does not fail the run. Investigate an illegal PV move before trusting a result. The runner writes evidence to `artifacts/results/sprt/<runId>/` in the main checkout, even when run from a linked worktree. Use `just check-pgn` on `games.pgn` for SPRT, or `just check-gauntlet-pgn` for gauntlets, and `just check-log` on the raw `fastchess.log` in that directory.

Interpretation rule:

- `candidate` is engine 1.
- `baseline` is engine 2.
- `H1 accepted` means the candidate is stronger (gain) or not weaker (non-regression).
- `H0 accepted` means the candidate is not accepted.

## Fixed-length matches

`just match --rounds <pairs>` plays exactly `2 x pairs` games of `HEAD` against `baseline` with the SPRT settings and no SPRT stop. `just match-dirty`, `just match-aws` and `just match-dirty-aws` take the same runner options, including `--book`, `--tc` and `--instance-type`. Use a match to measure something other than strength, such as how fast an opening book separates two engines.

A match ends `run.log` with one line, for example `Match result: nElo 39.52 +/- 34.05, Elo 22.62 +/- 19.56, games 400 (W 104, L 78, D 218), draws 54.5%, ptnml [3, 37, 99, 53, 8]`. The runner takes it from fastchess's final summary after checking that the summary names the plan's book, has `2 x pairs` games and `pairs` pentanomial pairs, and agrees with the PGN game count. It fails the run if fastchess reports `nan` or `inf`.

A match writes evidence to `artifacts/results/match/<runId>/` in the main checkout. It never writes a reuse key and is never reused, and it is not a strength verdict: only SPRT decides strength. Use `just check-pgn` and `just check-log` on its files.

## Baseline Rules

The `baseline` branch represents the last accepted engine.

Do not move or promote `baseline` unless explicitly asked.

On a reuse miss, the runner publishes both engines from frozen source snapshots. It does not check out or move `baseline`.

The `v=4` reuse key hashes candidate and baseline inputs within `global.json`, root MSBuild/NuGet config files when present, `src/Veloce`, and `src/Veloce.Uci`. It also includes the opening book file, PGN ply limit and SHA-256, match settings, concurrency, hash size, and execution target and runtime. AWS and local runs do not share reuse keys, and a fastchess upgrade invalidates local reuse. The runner reuses only decisions whose evidence passes validation. A verified decision ends `run.log` with `SPRT result: H0 accepted` or `SPRT result: H1 accepted`. Use `--no-reuse` to force a fresh run.

## AWS images and Elo gauntlets

Run `just aws-build-image` once per checkout to bake and pin the runner AMI. Rebuild when the worker, the opening book catalog in `src/Veloce.Runner/Domain/OpeningBooks.cs`, or packaged engine releases change. The bake downloads and verifies every pinned book, and a run fails before leasing if the pinned AMI lacks its book. Use `just aws-status` to list runner resources and `just aws-cleanup --dry-run` to preview cleanup. Use `just aws-cleanup` to remove expired resources. `just aws-cleanup --all` also terminates active runner instances. Run AWS commands only with the intended AWS profile.

Run `just gauntlet-aws` to estimate Veloce's Elo against the CCRL Blitz (2'+1") opponents pinned in `tools/runner/engines.json`. Gauntlets use a 256 MB hash and Ordo loose anchors (`-y`). On a calibrated EC2 instance type, the time control defaults to CCRL Blitz 2'+1" scaled by that instance's Stockfish 10 bench time at gauntlet load, which is `100+0.83` on `c7a.16xlarge`. Local gauntlets and uncalibrated instance types require `--tc`. To calibrate an instance type, follow `tools/ccrl-bench/README.md` and set `loadedStockfish10BenchMilliseconds` on its entry in `src/Veloce.Runner/Domain/AwsTypes.cs`. The result is an estimate anchored to CCRL Blitz, not an official CCRL rating. Use `--tc` and `--hash` to override either default. The runner writes the Ordo reports to `artifacts/results/gauntlet/<runId>/` in the main checkout. `just gauntlet` runs on the local host and needs `ordo` on `PATH` and host binaries in `artifacts/runner/opponents/<id>/`.

## Generated Files

Do not commit:

- `artifacts/`
- `worktrees/`
- `config.json`
- build output under `bin/` or `obj/`

Fastchess may generate `config.json` after interrupted runs. It is disposable.

## Code Guidelines

Keep search changes small and measurable.

Prefer simple implementations before adding infrastructure.

Do not add code comments without the user's consent. Put the reason in a name, a test or the commit subject instead.

For search or evaluation changes, add at least one focused test when the behavior can be expressed with a simple position.

## Commit Messages

Conventional Commits subject line only (e.g. `fix: deterministic zobrist keys`). Aim for 50 characters, 72 at most. No body.

## Merging Pull Requests

Merge pull requests with a rebase merge, not a squash merge, so each commit lands on `main` as written.

## Verification Checklist

Before reporting success:

```bash
just test
just compliance
```

For changes that alter bench, also report:

```bash
just sprt-dirty
```

or `just sprt-dirty-nonreg`, or explain why SPRT was not run.
