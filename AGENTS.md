# Agent Instructions

## Project Goal

Veloce is a UCI chess engine. The current workflow is designed for small search and evaluation iterations measured against the last accepted baseline with fastchess SPRT.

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

If the commit has the same source tree as a finished dirty run with the same settings, the reproducible SPRT reuses that result instead of replaying it. Commit exactly what the dirty run tested to get the reuse.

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

For a pure speed change, run `just bench-speed` (or `just bench-speed <runs>`, default 5). It alternates candidate and baseline bench runs and reports a speedup only when the candidate's slowest run beats the baseline's fastest, and a slowdown only in the reverse case. Anything else is inconclusive. On one machine, the same binary varies by about 1% in median between runs.

## Multi-threaded Changes

Bench, `just bench-speed` and the default SPRT all run 1 thread per engine. Most changes only need those, because single-threaded gains carry over to more threads.

A change also needs multi-threaded tests if it touches state shared between search threads (transposition table, `LazySmpSearch`, anything static or shared) or is meant to improve multi-threaded speed. The standard is 4 threads:

- speed: `just bench-speed-threads` (or `just bench-speed-threads <threads> <runs>`). It alternates candidate and baseline over UCI, searching each bench position for a fixed movetime, and compares aggregate nps with the same speedup, slowdown and inconclusive rule. Nodes differ between runs at more than 1 thread, so it never compares nodes. A higher nps is not a gain by itself: lazy SMP threads can search faster by duplicating work.
- strength: `just sprt-dirty-threads` or `just sprt-dirty-nonreg-threads`, then `just sprt-threads` or `just sprt-nonreg-threads` after committing, in addition to the 1-thread SPRT whenever bench changed.

Concurrency is divided by engine threads, so a 4-thread SPRT on a 6-performance-core Mac plays 1 game at a time. Run 4-thread SPRTs on a machine with more cores.

To find where search time goes before a speed change, run `just profile` and follow `.agents/skills/profiling/SKILL.md`.

## SPRT Setup

The SPRT script uses:

- opening book: `data/openings/8moves_v3.pgn`
- opening plies: `16`
- time control: `5+0.05`. `-Tc` overrides it, and `just sprt-tc` / `just sprt-nonreg-tc` default to `10+0.1`.
- adjudication: `-resign movecount=3 score=1000 twosided=true`, with `-maxmoves 200` as a backstop. No `-draw`.
- concurrency: performance cores minus 1 on macOS (`hw.perflevel0.physicalcpu`), physical cores minus 1 on Windows, logical CPUs minus 1 elsewhere, divided by engine threads. `-Concurrency` overrides it.
- gain SPRT (`just sprt`, `just sprt-dirty`): `elo0=0 elo1=10 alpha=0.05 beta=0.05 model=normalized`. Tighten to `[0, 5]` once gains get small.
- non-regression SPRT (`just sprt-nonreg`, `just sprt-dirty-nonreg`): `elo0=-10 elo1=0 alpha=0.05 beta=0.05 model=normalized`

A run fails if fastchess fails, if any game ends by time forfeit, illegal move, abandoned, stall or disconnect, or if the log has any `Illegal PV move` warning from either engine. An illegal PV move is a serious bug: investigate it before trusting any result. Check a PGN by hand with `just check-pgn <pgn>` and a log with `just check-log <log>`.

Interpretation rule:

- `candidate` is engine 1.
- `baseline` is engine 2.
- `H1 accepted` means the candidate is stronger (gain) or not weaker (non-regression).
- `H0 accepted` means the candidate is not accepted.

## Baseline Rules

The `baseline` branch represents the last accepted engine.

Do not move or promote `baseline` unless explicitly asked.

Do not compare against stale artifacts. SPRT should publish fresh binaries for both candidate and baseline.

Dirty SPRT results are useful for iteration. Each log records a `Reuse key` with the candidate and baseline source trees, mode, time control, rounds and engine threads. A run whose key matches a finished run with an SPRT decision reuses that result. A finished run writes `SPRT result: H0 accepted` or `SPRT result: H1 accepted` as its last log line. A run that was interrupted, failed a check or ran out of rounds is never reused. To force a fresh run, delete the old log.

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
