# SPSA tuning

`just spsa` tunes the search parameters that the engine's tuning build declares as `Tune_` UCI options. The runner publishes the tuning build (`-p:VeloceTune=true`) and reads each parameter's name, default and range from the build's `uci` reply. The fields of `SearchParameterSet` in `src/Veloce/Search/SearchParameters.cs` are the only list of parameters.

A tune plays the tuning build against itself in batches. For each batch, the runner draws a random direction for every parameter, moves each value one step in that direction for the `plus` engine and one step against it for the `minus` engine, and plays 8 game pairs between them with fastchess. The runner then moves every value toward the engine that won more games.

## Run a tune

Tunes run on a remote machine, like SPRTs (see `docs/remote.md`). If a remote run fails on credentials, quota or a missing image, tell the user instead of running locally.

1. Run `just spsa --remote`. It tunes every `Tune_` option of committed `HEAD` for 60,000 games at the SPRT settings. Add `--dirty` to tune the working tree.
2. Read the launch plan. It lists the candidate commit, the game count, the time control, the SPSA settings, every parameter with its start value and range, the concurrency and the target. A remote run also shows its lease limit and worst-case cost. Stop the run with Ctrl-C if a setting is wrong.
3. Leave the runner attached. It journals every batch. If the connection drops or the runner exits, resume the tune as described below. Only the batches that were playing are lost.

To tune some parameters and leave the rest at their defaults, pass `--only` once per option, for example `just spsa --remote --only Tune_ReverseFutilityMargin --only Tune_FutilityMargin`. To start a parameter away from its default, pass `--start NAME=VALUE`.

Before leasing a machine, the runner publishes the tuning build for the local machine and checks `--only` and `--start` against its `uci` reply. A misspelled option name therefore fails without cost.

Run locally only for a short check, for example `just spsa --games 64 --tc 1+0.01 --book 8moves --concurrency 8`. A local run omits `--remote`.

## Watch a tune

`just status` reports the newest run, or pass the run ID:

```
$ just status 20261218-044001-93ad7c6d
spsa 20261218-044001-93ad7c6d: tuning (runner pid 86650, last batch 0s ago)
  target:   local, 32 cores (session 1)
  settings: tc 1+0.01, 1 thread, 16 MB hash, concurrency 8, batches of 8 pairs, 8moves_v3.pgn
  games:    144 of 320 (45.0%)
  score:    plus 22 W, 24 L, 98 D
  eta:      1m 24s at 126 games/min
  values:   Tune_NullMoveMinDepth                    3 (3.00, start 3, range 1..6)
            Tune_NullMoveBaseReduction               3 (3.00, start 3, range 1..6)
            ...
  folder:   /home/you/veloce/artifacts/results/spsa/20261218-044001-93ad7c6d
  follow:   tail -f /home/you/veloce/artifacts/results/spsa/20261218-044001-93ad7c6d/run.log
```

Each `values` row shows the value rounded to an integer, then the exact value, the start value and the range. The `score` row counts games from the `plus` engine's side. It stays near even in a healthy tune, because the direction is random in every batch.

The headline is one of these states:

- `preparing`: the runner is publishing, leasing or checking the engine, and has dispatched no batch yet.
- `tuning`: batches are playing.
- `finished`: the tune reached its game cap.
- `stopped`: the tune ended early and can be resumed. The headline says whether you canceled it, the lease was ending, or the runner exited without recording why.
- `failed`: the session hit an error. The headline shows the error.

The status of a stopped or failed tune ends with the `just spsa resume` command that continues it. `just status` reads only local files and never connects to the remote machine. If the runner of a remote tune exited before the machine was terminated, the status warns you to check `just remote status`. During a remote tune, the status also warns when the lease would end before the game cap at the current pace.

## Resume a tune

Run `just spsa resume <run-id>`, with `--remote` to continue on a leased machine. The tune continues from the last line of its journal with the settings in its `plan.json`, so a resume accepts no tuning options. It rebuilds the engine from the `source/` snapshot in the run folder. Commits made after the tune started do not change it.

A tune stops before its game cap in these cases:

- You press Ctrl-C. The runner ends the session as canceled and prints the resume command.
- The remote lease is ending. The runner stops launching batches that would outlast the lease, waits for the batches in flight, and prints the resume command. This stop is not an error.
- The runner dies or loses the machine. Nothing is recorded, and `just status` reports that the runner exited.

A resume never replays a batch. Batches that were playing when the tune stopped are lost, which costs at most one batch per game slot.

To play past the original cap, pass a larger `--games`, for example `just spsa resume <run-id> --remote --games 90000`. The step size and learning rate continue along the schedule of the original game count.

If the runner is killed, its fastchess processes can keep playing until their batch ends, and a `veloce-spsa-*` directory can stay in the system temporary directory. Wait for the processes to exit before you resume on the same machine.

## Read the result

A finished tune prints one row per parameter, and `just status <run-id>` prints the same rows later. To use the values, write the rounded numbers into the field defaults of `SearchParameterSet`, then verify the change like any search change: `just bench-check`, then `just sprt --remote`.

SPSA does not decide strength. Only the SPRT does.

The run folder is `artifacts/results/spsa/<runId>/` in the main checkout, even when you run from a linked worktree:

- `plan.json` holds the settings, the seed and the parameters.
- `journal.ndjson` holds one line per applied batch, with the perturbed values, the score and the values after the update.
- `session.json` describes the newest session, including its target and how it ended.
- `run.log` holds the runner's output from every session.
- `source/` holds the engine source that every session builds.

## Choose the learning rate

`--learning-rate` sets how far a batch result moves the values. The default of 0.002 is the value fishtest uses. Nobody has checked it against Veloce yet, so run the recovery check before the first full tune.

The recovery check starts one parameter away from its default and looks for a tune that moves it back:

```sh
just spsa --remote --only Tune_ReverseFutilityMargin --start Tune_ReverseFutilityMargin=40 --games <games> --learning-rate 0.01
```

`Tune_ReverseFutilityMargin` defaults to 80. Compare a few rates, for example 0.002, 0.01 and 0.05, and use one that moves the value clearly toward 80. Then make that rate the default in `SpsaGains.DefaultLearningRate`.

Start the check below the default, not at 300. At a margin of 300 the pruning rarely fires, so the games can't tell 285 from 315. Two remote checks of 16,000 games at the SPRT settings and a rate of 0.05 show this:

- From 300, the value ended at 299. The `plus` side won 7 more net games than the `minus` side over 1,000 batches.
- From 40, the value ended at 70, but it ranged from 36 to 101 on the way. The side closer to 80 won 57 more net games.

Neither check proves recovery. Use more games, or a parameter with a steeper effect, before you pick a rate.

Start the check inside the range, not at a bound. A value at a bound can move in one direction only, so it leaves the bound even when the games show no preference.

## Cost

A remote tune leases one machine for at most 18,000 seconds (5 hours) by default. On `c7a.16xlarge` the launch plan shows a worst-case cost of $16.43 for that lease. `--max-seconds` accepts 300 to 43,200.

If the lease is too short for the game cap, the tune stops cleanly and you resume it on a new lease. Each resume publishes and uploads the engine again.

A remote tune runs fastchess from the runner image over SSH and uploads the engine itself, so it needs no image rebuild. It fails before leasing if the pinned image lacks the opening book.

## Settings

- `--games` defaults to 60,000. `--batch-pairs` defaults to 8, so a batch is 16 games.
- The time control, hash and opening book default to the SPRT's: `5+0.05`, 16 MB and `UHO_Lichess_4852_v1.epd`. Change them with `--tc`, `--hash` and `--book`. Engines always search on 1 thread.
- Adjudication matches the SPRT: `-resign movecount=3 score=1000 twosided=true` and `-maxmoves 200`.
- Concurrency defaults to the host's cores minus one. Use `--concurrency` to override it. Each game slot runs its own batch, so a 60,000-game tune on 64 cores keeps 63 batches in flight.
- A short tune keeps fewer batches in flight, at most one per 64 game pairs of the cap at the default batch size, and gives each batch several game slots instead. Fewer batches in flight means each update uses fresher values.
- `--seed` fixes the random directions, the rounding and the opening order. The default is random, and `plan.json` records it.
- The step for a parameter starts at a twentieth of its range and shrinks as `k^-0.101`, where `k` counts game pairs. The size of an update shrinks as `(A + k)^-0.602`, where `A` is a tenth of the game pairs in `--games`.

## Rejected batches

The runner drops a batch and replays its game pairs under a new batch number when any of these happens:

- fastchess fails, or prints no result for `plus` against `minus`.
- An engine does not know a `Tune_` option.
- A game ends by illegal move, abandonment, stall, disconnect or time loss.
- An engine produces an `Illegal PV move` warning.
- The number of games played or saved differs from the batch size.

`run.log` records each dropped batch with its reason. The session fails when as many batches in a row are dropped as the tune keeps in flight, with a minimum of 4.
