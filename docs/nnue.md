# Train and check an NNUE net

## Set up the trainer

On NixOS under WSL, enter `nix-shell tools/nnue/shell.nix` from the repo root. The shell links CUDA 13.3 libraries to match the Windows driver. Keep `LD_LIBRARY_PATH=/usr/lib/wsl/lib` when running the built `nnue` binary outside the shell. Without it, the trainer segfaults under WSL.

On a Mac, use the Rust toolchain with Metal. `just nnue` builds with `metal` on macOS and `cuda` elsewhere.

## Prepare the data

Get the Leela data in bullet format from [the `S2` folder of `linrock/bullet-training-data`](https://huggingface.co/datasets/linrock/bullet-training-data/tree/main/S2). The folder contains 12 files of about 9 GB compressed and about 547 million positions each. Positions from one game are adjacent, so shuffle each file before training. Keep the data on the Linux filesystem under WSL, not under `/mnt/c`.

Build `bullet-utils` from the same bullet revision as [`tools/nnue/Cargo.toml`](../tools/nnue/Cargo.toml):

```sh
cargo install --git https://github.com/jw1912/bullet \
	--rev d8a6bee2654fa47c2ac826a5562d72287d703016 bullet-utils
```

Put the archives under `artifacts/nnue/data` and name them by iteration, for example `s2-iter1.bin.zst`. In that directory, check and decompress each archive, then shuffle the result:

```sh
zstd -t s2-iter1.bin.zst
zstd -d s2-iter1.bin.zst -o s2-iter1.bin
bullet-utils shuffle --input s2-iter1.bin --output s2-iter1.shuf.bin --mem-used-mb 16384
```

Keep one file out of training for the loss check. Interleave the shuffled training files to mix positions from several files in each batch. The current net used files 1 to 8, with 4,377,738,697 positions total:

```sh
bullet-utils interleave --output s2-iter1-8.shuf.bin s2-iter{1..8}.shuf.bin
```

## Train the net

Run the trainer from the repo root:

```sh
just nnue train --data artifacts/nnue/data/s2-iter1-8.shuf.bin \
	--id kb10-1024-400-d8-wdl25 --wdl 0.25
```

This run left `--hidden`, `--superbatches`, and `--lr-step` at their defaults of 1024, 400, and 180. Use those flags to change the width of each side's accumulator, the length of the run, or the learning-rate step. Each superbatch is 6,104 batches of 16,384 positions. The learning rate starts at 0.001 and drops by a factor of 10 every `--lr-step` superbatches.

`--wdl` sets the weight of the game result in the training target, from 0 to 1. The rest of the weight goes to Leela's evaluation. The default is `0.25`. With the same scale fit, a 512-wide net trained at 0.25 beat one trained at 0.75 by 12.66 ± 8.63 Elo over 2,196 SPRT games. A weight of 0.10 showed no gain over 0.25 in 2,286 games.

The trainer writes `artifacts/nnue/checkpoints/<id>-<superbatch>/quantised.bin` every 10 superbatches and at the end. With king buckets, the RTX 4080 SUPER processed about 20 million positions per second at width 256, 11 million at 512, and 5.6 million at 1024. A 400-superbatch run at 1024 takes about two hours.

## Match the engine's net shape

The engine sets the width to 1024 in `Network.HiddenSize` and uses 10 king buckets from `FeatureTable.BucketLayout` and `FeatureTable.BucketCount`. It has eight output buckets based on piece count. The reference evaluator and trainer use the matching constants in [`tools/nnue/src/net.rs`](../tools/nnue/src/net.rs).

To change width in the engine, set `Network.HiddenSize` and supply a net trained with that `--hidden` value. Update `NetworkTests.BulletFileLength` for the new width. To change the king layout, update `FeatureTable.BucketLayout`, `FeatureTable.BucketCount`, and Rust's `INPUT_BUCKET_LAYOUT`. Update the feature row and file-length expectations in the tests, and supply a net trained with the new layout.

The net file has no header. `EvalFile` accepts a file of the right length even if the net uses a different input layout. The engine then evaluates with the wrong layout. Run the loss check before trusting such a file.

## Check and ship the net

Set `net` to the path to `quantised.bin`, `train` to a training data file, and `heldout` to a data file the net did not train on. Set `wdl` to the value of `--wdl` used to train the net, or `0.25` if you used the default.

1. Run `just nnue loss --net "$net" --data "$train" --count 2000000 --wdl "$wdl"`. Compare it with bullet's final running loss. A wrong file layout can make the loss several times larger.
2. Run `just nnue loss --net "$net" --data "$heldout" --count 2000000 --wdl "$wdl"`. A growing gap between the training and held-out losses indicates overfitting. The 10-king-bucket run on one file showed that gap. The run on eight files removed it.
3. Run `just nnue-fit-scale "$net"`. Set `OutputPerPestoCentipawn` in `src/Veloce/Evaluation/Nnue/Network.cs` to the printed `k`, not the rounded eval scale. The recipe calls `fit-scale` on the 5,000 FENs in `data/nnue/fit-fens.txt` and the corresponding centipawn scores from `main` at `4b37d91`. The fit uses only positions within 200 target centipawns of balance so that lopsided positions don't shrink the scores where pruning margins apply. On the same net, scale 116 from the near-balance fit beat scale 95 from the all-positions fit by 12.49 ± 8.31 Elo over 2,088 SPRT games. Use the same targets for each net to preserve the centipawn scale. To print scores for a different FEN file, run `just nnue-evals <fens>` with the engine that should supply the targets. The engine multiplies the fitted scale by `GainOverFittedScale` in the same file, which is 1.52. That gain came from an SPRT sweep of the scale on one net. A scale of 133 beat 116 by 11.56 ± 8.07 Elo, and 176 beat 133 by 11.57 ± 7.96. Tests of 215 and 240, and of a gain of 1.70 on the current net, were stopped without a clear gain. The gain stays the same when the net changes.
4. Replace `src/Veloce/Evaluation/Networks/default.nnue` with the new net. Run `just nnue-check "$net"`. It compares the candidate's embedded net with the reference at the candidate's compiled `EvalScale`. The default 2,400 FENs cover every king bucket for both colors, both mirror sides, and both sides to move. Require zero mismatches.
5. Run `dotnet test` and `just compliance`. Then run the gain SPRT in [SPRT and fixed-length matches](sprt.md).
