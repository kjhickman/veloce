# Veloce

A high-performance chess engine written in C#.

Prebuilt binaries for Windows, macOS and Linux are attached to each [release](../../releases).

## Features

- UCI compatible
- NNUE evaluation
- Multi-threaded search (Lazy SMP)
- Syzygy tablebase support
- MultiPV
- Board representation, move generation and Syzygy probing from [ChessLite](https://www.github.com/kjhickman/ChessLite)

## Development requirements

- .NET 11 SDK
- [just](https://github.com/casey/just) to run the recipes in `justfile`
- [fastchess](https://github.com/Disservin/fastchess) on `PATH` for `just compliance`, SPRTs and matches

Optional:

- [Ordo](https://github.com/michiguel/Ordo) on `PATH` for local Elo gauntlets
- AWS CLI v2, Docker with Buildx, and OpenSSH to run matches on a remote machine, which is an AWS EC2 instance today (see [`docs/remote.md`](docs/remote.md))
- A Rust toolchain and a GPU to train networks with `tools/nnue`: a Mac with Metal, or an NVIDIA card with the CUDA Toolkit and `CUDA_PATH` set. On NixOS under WSL, `nix-shell tools/nnue/shell.nix` provides the toolchain and the CUDA libraries

Run `dotnet test` to build and run the tests, and `just` to list every recipe. The testing workflow is described in [`docs/`](docs).

## Acknowledgments

- For the inspiration to start this project, [this video](https://youtu.be/w4FFX_otR-4?si=gOWyYTxIoEBOXrBn) by [Bartek Spitza](https://github.com/bartekspitza)
- The chess programming community at the [Chess Programming Wiki](https://www.chessprogramming.org)
- Veloce uses a neural network trained with [bullet](https://github.com/jw1912/bullet) on [data provided by the Leela Chess Zero project](https://storage.lczero.org/files/training_data), which is made available under the [Open Database License](https://opendatacommons.org/licenses/odbl/odbl-10.txt) (ODbL) 1.0. Veloce reads it in the [bullet format conversion](https://huggingface.co/datasets/linrock/bullet-training-data) by linrock.
- ChessLite's Syzygy tablebase prober is a C# port of [Fathom](https://github.com/jdart1/Fathom), distributed under the MIT License (see [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md))
