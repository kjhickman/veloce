# Veloce

A *temporarily* low-performance chess engine written in C# for GUIs that support the Universal Chess Interface (UCI).

## Requirements

- .NET 11 SDK (`11.0.100` or a later patch, pinned in `global.json`)

## Solution structure

- `Veloce` contains the engine and uses ChessLite for board representation and move generation.
- `Veloce.Uci` is the UCI executable.
- `Veloce.Runner` runs SPRT matches and Elo gauntlets locally or on Fly.io.
- `Veloce.UnitTests` and `Veloce.Runner.UnitTests` test the engine and runner.

## Run a local SPRT

Install fastchess and put it on `PATH`. Use `just sprt` to compare committed `HEAD` with the `baseline` branch, or `just sprt-dirty` to test uncommitted engine changes. Use `just sprt-nonreg` for a non-regression test.

The runner writes evidence to `artifacts/results/sprt/<runId>/`. Pass the raw `fastchess.log` from that directory to `just check-log`. The `v=2` reuse key hashes scoped engine inputs, opening book, match settings, concurrency, and execution target and runtime, so Fly and local runs do not reuse each other's decisions. Use `dotnet run --project src/Veloce.Runner -- sprt --no-reuse` to skip reuse.

## Run a tournament on Fly.io

Sign in with `fly auth login` and install Docker with Buildx. Run `just fly-build-image` once to build and record the image digest. Use `just fly-build-image --remote` to build on Fly instead. Rebuild when the worker, opening book, or packaged engine releases change.

Run `just sprt-fly` to stream a match from an ephemeral `performance-16x` Machine in `iad` under the `personal` organization. Fly recipes accept runner options, such as `just sprt-fly --no-reuse`. Run `just fly-status` to list runner Machines. Use `just fly-cleanup --dry-run` to preview expired Machines, `just fly-cleanup` to remove expired ones, or `just fly-cleanup --all` to remove all runner-owned Machines.

Run `just gauntlet-fly` to estimate Veloce's Elo against the five CCRL 40/15 engines in [`tools/runner/engines.json`](tools/runner/engines.json). Gauntlets default to `10+0.1` and Ordo loose anchors (`-y`) using each opponent's CCRL rating and uncertainty. The resulting rating is an estimate anchored to CCRL at the match time control, not an official CCRL 40/15 rating. The runner writes `ratings.txt` and `ratings.csv` from Ordo to `artifacts/results/gauntlet/<runId>/`. To run locally with `just gauntlet`, put `ordo` on `PATH` and install native opponent binaries at `artifacts/runner/opponents/<id>/<id>` with `.exe` on Windows.

See [`AGENTS.md`](AGENTS.md) for the search iteration workflow, checks, and baseline rules.

## Acknowledgments

- For the inspiration to start this project, [this video](https://youtu.be/w4FFX_otR-4?si=gOWyYTxIoEBOXrBn) by [Bartek Spitza](https://github.com/bartekspitza)
- The chess programming community at the [Chess Programming Wiki](https://www.chessprogramming.org)
