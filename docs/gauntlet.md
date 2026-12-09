# Elo gauntlets

Run `just gauntlet --aws` to estimate Veloce's Elo against the five CCRL Blitz (2'+1") engines pinned in `tools/runner/engines.json`. The result is an estimate anchored to CCRL Blitz at the match time control, not an official CCRL rating.

## Settings

- Gauntlets use a 256 MB hash and Ordo loose anchors (`-y`) with each opponent's CCRL rating and uncertainty.
- Gauntlets always use the `8moves_v3.pgn` opening book.
- On a calibrated EC2 instance type, the time control defaults to CCRL Blitz 2'+1" scaled by that instance's Stockfish 10 bench time at gauntlet load, which is `100+0.83` on `c7a.16xlarge`. Local gauntlets and uncalibrated instance types require `--tc`. To calibrate an instance type, follow `tools/ccrl-bench/README.md` and set `loadedStockfish10BenchMilliseconds` on its entry in `src/Veloce.Runner/Domain/AwsTypes.cs`.
- Use `--tc` and `--hash` to override the defaults, for example `just gauntlet --tc 10+0.1 --hash 16` for a quick check.

The runner does not replicate CCRL's setup exactly: it plays without tablebases, and fastchess resign adjudication ends lopsided games early.

## Results

The runner writes `ratings.txt` and `ratings.csv` from Ordo to `artifacts/results/gauntlet/<runId>/` in the main checkout.

A time loss is a game result that Ordo counts, so it does not fail a gauntlet. Any other failure listed in `docs/sprt.md` does, except that only Veloce's illegal PV moves count.

## Local gauntlets

`just gauntlet` without `--aws` runs on the local host. Put `ordo` on `PATH` and install native opponent binaries at `artifacts/runner/opponents/<id>/<id>`, with `.exe` on Windows.
