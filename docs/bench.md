# Bench and speed

`just bench` searches a fixed set of positions to a fixed depth on 1 thread and prints `NNUE kernel: <name>` followed by `Bench: <nodes> nodes <nps> nps`. The node count is a fingerprint of search behavior. `just bench-check` runs bench for the candidate and the baseline and says whether the node count changed.

Compare nps only when the bench node count is unchanged, that is, for a pure speed change.

## Pure speed changes

Run `just bench-speed`, or `just bench-speed <runs>` (default 9). The runner prints a launch plan before publishing, probes the NNUE kernel (`PlatformKernel`) for candidate and baseline, then alternates candidate and baseline runs. Each run sends `bench` to one engine process three times over UCI and times only the third, so the measurement sees JIT-optimized code as games do. It pairs each run into candidate/baseline nps ratios and prints a verdict: speedup, slowdown or inconclusive. It needs a median ratio of at least 1.015 (or at most 1/1.015) with at least 80% of pairs agreeing. It prints the 1-minute load average at the start and end, and warns when other load reaches a quarter of the logical cores, because that can skew nps.

To find where search time goes before a speed change, run `just profile` (default bench depth 12) and follow `.agents/skills/profiling/SKILL.md`. It runs `Veloce.Uci bench <depth>` from process start with EventPipe sampling, saves the trace under `artifacts/profiles/<timestamp>-local-<kernel>.nettrace`, and runs `dotnet-trace report`. For multi-threaded speed, see `docs/multi-threaded.md`.
