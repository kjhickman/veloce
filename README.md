# Veloce

A *temporarily* low-performance chess engine written in C# for GUIs that support the Universal Chess Interface (UCI).

## Requirements

- .NET 11 SDK (`11.0.100` or a later patch, pinned in `global.json`)

## Solution structure

- `Veloce` contains the engine and uses ChessLite for board representation and move generation.
- `Veloce.Uci` is the UCI executable.
- `Veloce.Runner` runs SPRT matches and Elo gauntlets locally or on AWS EC2.
- `Veloce.UnitTests` and `Veloce.Runner.UnitTests` test the engine and runner.

## Run a local SPRT

Install fastchess and put it on `PATH`. Use `just sprt` to compare committed `HEAD` with the `baseline` branch, or `just sprt-dirty` to test uncommitted engine changes. Use `just sprt-nonreg` for a non-regression test. These recipes accept runner options, for example `just sprt-dirty --book 8moves` to play from `8moves_v3.pgn` instead of the default UHO book.

The runner writes evidence to `artifacts/results/sprt/<runId>/` in the main checkout, even when run from a linked worktree. Pass the raw `fastchess.log` from that directory to `just check-log`. The `v=4` reuse key hashes scoped engine inputs and includes the opening book file, PGN ply limit and SHA-256, match settings, concurrency, hash size, and execution target and runtime, so AWS and local runs do not reuse each other's decisions. Use `dotnet run --project src/Veloce.Runner -- sprt --no-reuse` to skip reuse.

Use `just match --rounds <pairs>` to play a fixed number of opening pairs against `baseline` with the SPRT settings and no SPRT stop, for example to compare opening books with `just match-aws --rounds 5000 --book 8moves`. It reports nElo with its error bar, the draw rate and the pentanomial, writes evidence to `artifacts/results/match/<runId>/`, and never records or reuses an SPRT decision.

The runner knows only the opening books pinned by SHA-256 in `src/Veloce.Runner/Domain/OpeningBooks.cs`. Local runs read committed books from `data/openings/` and download any other pinned book once into `artifacts/runner/books/` in the main checkout.

## Run a tournament on AWS EC2

1. Install AWS CLI v2, Docker with Buildx, and OpenSSH. Sign in to AWS, for example with `aws sso login`. Set `AWS_PROFILE` if you use a named profile.
2. In `us-east-2`, use an account with a default VPC and a public default subnet in an Availability Zone that offers the instance type. The AWS identity needs EC2 launch, tag, describe, stop, image creation, and cleanup permissions. It also needs `ssm:GetParameter` for the Canonical Ubuntu base image, Scheduler list, create, read, and delete permissions, and IAM permissions to manage and pass the `veloce-runner-watchdog` role to Scheduler.
3. Run `just aws-build-image` to bake and pin the runner AMI in this checkout. Rebuild when the worker, the opening book catalog in `src/Veloce.Runner/Domain/OpeningBooks.cs`, or packaged engine releases change. The bake downloads and verifies every pinned book. If you already have a compatible runner AMI in `us-east-2`, pass `--ami <id>` to the match instead.
4. Run `just sprt-aws` to stream an on-demand match over SSH. Check `sprt --help` for the current default instance type. Once you have HPC vCPU quota, use `just sprt-aws --instance-type hpc6a.48xlarge`. The Standard vCPU quota must fit the default match host and the `t3.medium` builder if you want to run both at once.

AWS recipes accept runner options such as `--max-seconds`, and the AWS SPRT recipes also accept `--no-reuse`. Leases default to 14,400 seconds and accept 300 to 43,200. The runner allows SSH from your discovered public IPv4 address only. If your SSH egress differs, pass `--ssh-cidr <network>` to the run or to `just aws-build-image`.

The runner verifies termination before it reports success. Independently, the guest has a fixed systemd deadline timer and EventBridge Scheduler has a one-time terminate request. The runner tags leases and sweeps expired resources before each launch. Run `just aws-status` to list instances, watchdogs, and leftovers. Use `just aws-cleanup --dry-run` to preview cleanup, `just aws-cleanup` to remove expired resources, or `just aws-cleanup --instance <id>` to terminate one runner instance. `just aws-cleanup --all` also terminates active runner instances in the account. Cleanup does not deregister AMIs or delete their snapshots.

Run `just gauntlet-aws` to estimate Veloce's Elo against the five CCRL Blitz engines in [`tools/runner/engines.json`](tools/runner/engines.json). Gauntlets use a 256 MB hash and Ordo loose anchors (`-y`) with each opponent's CCRL rating and uncertainty. On a calibrated EC2 instance type, the time control defaults to CCRL Blitz 2'+1" scaled by that instance's Stockfish 10 bench time, which is `100+0.83` on `c7a.16xlarge`. Local gauntlets and uncalibrated instance types require `--tc`. [`tools/ccrl-bench/README.md`](tools/ccrl-bench/README.md) explains how to calibrate an instance type. Use `--tc` and `--hash` to override the defaults, for example `just gauntlet --tc 10+0.1 --hash 16` for a quick check. The resulting rating is an estimate anchored to CCRL Blitz at the match time control, not an official CCRL rating. Local runs do not replicate CCRL's setup exactly: the runner has no tablebases, and fastchess resign adjudication ends lopsided games early. The runner writes `ratings.txt` and `ratings.csv` from Ordo to `artifacts/results/gauntlet/<runId>/` in the main checkout. To run locally with `just gauntlet`, put `ordo` on `PATH` and install native opponent binaries at `artifacts/runner/opponents/<id>/<id>` with `.exe` on Windows.

See [`AGENTS.md`](AGENTS.md) for the search iteration workflow, checks, and baseline rules.

## Acknowledgments

- For the inspiration to start this project, [this video](https://youtu.be/w4FFX_otR-4?si=gOWyYTxIoEBOXrBn) by [Bartek Spitza](https://github.com/bartekspitza)
- The chess programming community at the [Chess Programming Wiki](https://www.chessprogramming.org)
- Veloce uses a neural network trained with [bullet](https://github.com/jw1912/bullet) on [data provided by the Leela Chess Zero project](https://storage.lczero.org/files/training_data), which is made available under the [Open Database License](https://opendatacommons.org/licenses/odbl/odbl-10.txt) (ODbL) 1.0. Veloce reads it in the [bullet format conversion](https://huggingface.co/datasets/linrock/bullet-training-data) by linrock.
