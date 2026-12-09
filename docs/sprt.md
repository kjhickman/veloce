# SPRT and fixed-length matches

`Veloce.Runner` plays a candidate engine against the `baseline` branch with fastchess. The candidate is committed `HEAD`, or the working tree for the `dirty` recipes. The candidate is engine 1 and the baseline is engine 2.

## Workflow

SPRTs run on AWS by default (see `docs/aws.md`). If an AWS run fails on credentials, quota or a missing image, tell the user instead of running locally.

1. Before committing, run a dirty SPRT: `just sprt-dirty-aws` for a change meant to gain strength, or `just sprt-dirty-nonreg-aws` for a change that isn't. For a shorter exploratory run, add `--rounds 200`.
2. After committing, run the reproducible SPRT with `just sprt-aws` or `just sprt-nonreg-aws`. If the committed engine inputs and run settings match a verified decision from a dirty run, the runner reuses that decision, so commit the engine inputs the dirty run tested. AWS and local runs don't share reuse. Use `--no-reuse` to force a fresh run.
3. To confirm a borderline result at a longer time control, add `--tc`, for example `just sprt-aws --tc 10+0.1`.

Only run `just promote-baseline` when explicitly instructed.

The recipes pass extra options to the runner, for example `just sprt-dirty-aws --book 8moves`. Run `dotnet run --project src/Veloce.Runner -- sprt --help` to list them.

Run locally only when the user asks. The local recipes drop the `-aws` suffix: `just sprt-dirty`, `just sprt-dirty-nonreg`, `just sprt` and `just sprt-nonreg`.

## Reading the result

A finished SPRT ends `run.log` with `SPRT result: H1 accepted` or `SPRT result: H0 accepted`.

- `H1 accepted` means the candidate is stronger (gain) or not weaker (non-regression).
- `H0 accepted` means the candidate is not accepted.

The runner fails the run if fastchess fails, if any game ends by illegal move, abandonment, stall, disconnect or time loss, or if either engine produces an `Illegal PV move` warning. Investigate an illegal PV move before trusting a result. Evidence is in `artifacts/results/sprt/<runId>/` in the main checkout, even when run from a linked worktree.

## Settings

- The opening book defaults to `UHO_Lichess_4852_v1.epd`, with no ply limit. Pass `--book 8moves` for `data/openings/8moves_v3.pgn` at 16 plies. `src/Veloce.Runner/Domain/OpeningBooks.cs` pins every known book by SHA-256.
- The time control is `5+0.05`.
- Adjudication uses `-resign movecount=3 score=1000 twosided=true` and `-maxmoves 200`. It does not use `-draw`.
- Concurrency defaults to the host's cores minus one, divided by engine threads. Use `--concurrency` to override it.
- Gain SPRT uses `elo0=0 elo1=10 alpha=0.05 beta=0.05 model=normalized`. Tighten the bounds to `[0, 5]` with `--elo1 5` once gains get small.
- Non-regression SPRT uses `elo0=-10 elo1=0 alpha=0.05 beta=0.05 model=normalized`.

## Fixed-length matches

`just match-aws --rounds <pairs>` plays exactly `2 x pairs` games of `HEAD` against `baseline` with the SPRT settings and no SPRT stop. Add `--dirty` to play the working tree, or use `just match` to run locally. Use a match to measure something other than strength, such as how fast an opening book separates two engines, for example `just match-aws --rounds 5000 --book 8moves`.

A match ends `run.log` with one line, for example `Match result: nElo 39.52 +/- 34.05, Elo 22.62 +/- 19.56, games 400 (W 104, L 78, D 218), draws 54.5%, ptnml [3, 37, 99, 53, 8]`, and writes evidence to `artifacts/results/match/<runId>/`. A match is never reused and is not a strength verdict. Only SPRT decides strength.
