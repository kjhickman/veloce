# Multi-threaded changes

Bench, `just bench-speed` and the default SPRT all run 1 thread per engine. Most changes only need those, because single-threaded gains carry over to more threads.

A change also needs multi-threaded tests if it touches state shared between search threads (transposition table, `LazySmpSearch`, anything static or shared) or is meant to improve multi-threaded speed. The standard is 4 threads.

## Speed

Run `just bench-speed-threads`, or `just bench-speed-threads <threads> <runs>`. Add `--remote` to measure on the SPRT hardware (`just bench-speed-threads 4 9 --remote` or `just bench-speed --threads 4 --remote`). It alternates candidate and baseline over UCI, searching each bench position for a fixed movetime, and judges the paired aggregate nps ratios with the same speedup, slowdown and inconclusive rule as `just bench-speed` (see `docs/bench.md` and `docs/remote.md`). Nodes differ between runs at more than 1 thread, so it never compares nodes.

A higher nps is not a gain by itself: lazy SMP threads can search faster by duplicating work.

## Strength

Before committing, run `just sprt --remote --dirty --engine-threads 4` or `just sprt --remote --dirty --mode nonreg --engine-threads 4`. After committing, run `just sprt --remote --engine-threads 4` or `just sprt --remote --mode nonreg --engine-threads 4`. These are in addition to the 1-thread SPRT whenever bench changed.

Concurrency is divided by engine threads, so a 4-thread SPRT on a 6-performance-core Mac plays 1 game at a time. That's why these run on a remote machine.
