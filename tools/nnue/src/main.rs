mod net;
mod sample;
mod train;

use std::{
    collections::HashMap,
    fs::File,
    io::{BufReader, Read},
    process::ExitCode,
};

use net::{DEFAULT_HIDDEN_SIZE, Network, SCALE};

const DEFAULT_SUPERBATCHES: usize = 400;
const DEFAULT_LR_STEP: usize = 180;
const DEFAULT_WDL: f64 = 0.25;
const DEFAULT_SAMPLE_COUNT: usize = 20;
const MAX_FIT_TARGET_CP: f64 = 200.0;

fn usage() -> String {
    format!(
        "usage:
  nnue train --data <file> --id <name> [--hidden {hidden}] [--superbatches {superbatches}] [--lr-step {lr_step}] [--wdl <fraction>]
  nnue eval --net <file> --fens <file> [--scale {scale}]
  nnue fit-scale --net <file> --fens <file> --centipawns <file>
  nnue loss --net <file> --data <file> --count <N> [--wdl <fraction>]
  nnue sample --data <file> [--count {sample_count}]

  --wdl is the game-result weight in the target, from 0 to 1 (default {wdl}).",
        hidden = DEFAULT_HIDDEN_SIZE,
        superbatches = DEFAULT_SUPERBATCHES,
        lr_step = DEFAULT_LR_STEP,
        scale = SCALE,
        sample_count = DEFAULT_SAMPLE_COUNT,
        wdl = DEFAULT_WDL,
    )
}

enum Command {
    Train {
        data: String,
        id: String,
        hidden: usize,
        superbatches: usize,
        lr_step: usize,
        wdl: f32,
    },
    Eval {
        net: String,
        fens: String,
        scale: i32,
    },
    FitScale {
        net: String,
        fens: String,
        centipawns: String,
    },
    Loss {
        net: String,
        data: String,
        count: usize,
        wdl: f32,
    },
    Sample {
        data: String,
        count: usize,
    },
}

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let result = parse(&args).and_then(|command| match command {
        Command::Train {
            data,
            id,
            hidden,
            superbatches,
            lr_step,
            wdl,
        } => {
            train::run(&data, &id, hidden, superbatches, lr_step, wdl);
            Ok(())
        }
        Command::Eval { net, fens, scale } => eval(&net, &fens, scale),
        Command::FitScale {
            net,
            fens,
            centipawns,
        } => fit_scale(&net, &fens, &centipawns),
        Command::Loss {
            net,
            data,
            count,
            wdl,
        } => loss(&net, &data, count, f64::from(wdl)),
        Command::Sample { data, count } => sample::run(&data, count),
    });

    match result {
        Ok(()) => ExitCode::SUCCESS,
        Err(message) => {
            eprintln!("{message}");
            ExitCode::FAILURE
        }
    }
}

fn parse(args: &[String]) -> Result<Command, String> {
    let (name, rest) = args.split_first().ok_or_else(usage)?;
    let mut flags = Flags::parse(rest)?;

    let command = match name.as_str() {
        "train" => Command::Train {
            data: flags.required("data")?,
            id: flags.required("id")?,
            hidden: flags.number("hidden", DEFAULT_HIDDEN_SIZE)?,
            superbatches: flags.number("superbatches", DEFAULT_SUPERBATCHES)?,
            lr_step: flags.number("lr-step", DEFAULT_LR_STEP)?,
            wdl: flags.wdl()?,
        },
        "eval" => Command::Eval {
            net: flags.required("net")?,
            fens: flags.required("fens")?,
            scale: flags.number("scale", SCALE)?,
        },
        "fit-scale" => Command::FitScale {
            net: flags.required("net")?,
            fens: flags.required("fens")?,
            centipawns: flags.required("centipawns")?,
        },
        "loss" => Command::Loss {
            net: flags.required("net")?,
            data: flags.required("data")?,
            count: flags
                .required("count")?
                .parse()
                .map_err(|_| "--count must be a positive integer")?,
            wdl: flags.wdl()?,
        },
        "sample" => Command::Sample {
            data: flags.required("data")?,
            count: flags.number("count", DEFAULT_SAMPLE_COUNT)?,
        },
        _ => return Err(format!("unknown command '{name}'\n{}", usage())),
    };

    flags.reject_unused()?;
    Ok(command)
}

struct Flags(HashMap<String, String>);

impl Flags {
    fn parse(args: &[String]) -> Result<Self, String> {
        let mut values = HashMap::new();
        for pair in args.chunks(2) {
            let name = pair[0]
                .strip_prefix("--")
                .ok_or_else(|| format!("expected a --flag, got '{}'\n{}", pair[0], usage()))?;
            let value = pair
                .get(1)
                .ok_or_else(|| format!("--{name} needs a value"))?;
            values.insert(name.to_string(), value.clone());
        }
        Ok(Self(values))
    }

    fn required(&mut self, name: &str) -> Result<String, String> {
        self.0
            .remove(name)
            .ok_or_else(|| format!("missing --{name}\n{}", usage()))
    }

    fn number<T: std::str::FromStr>(&mut self, name: &str, default: T) -> Result<T, String> {
        match self.0.remove(name) {
            Some(value) => value
                .parse()
                .map_err(|_| format!("--{name} must be a number, got '{value}'")),
            None => Ok(default),
        }
    }

    fn reject_unused(&self) -> Result<(), String> {
        match self.0.keys().next() {
            Some(name) => Err(format!("unknown flag --{name}\n{}", usage())),
            None => Ok(()),
        }
    }

    fn wdl(&mut self) -> Result<f32, String> {
        let wdl = self.number("wdl", DEFAULT_WDL)?;
        if !(0.0..=1.0).contains(&wdl) {
            return Err(format!("--wdl must be between 0 and 1, got {wdl}"));
        }
        Ok(wdl as f32)
    }
}

fn eval(net: &str, fens: &str, scale: i32) -> Result<(), String> {
    visit_fen_scores(net, fens, scale, |score| println!("{score}"))
}

fn visit_fen_scores(
    net: &str,
    fens: &str,
    scale: i32,
    mut visit: impl FnMut(i64),
) -> Result<(), String> {
    let network = Network::parse(&std::fs::read(net).map_err(|e| format!("{net}: {e}"))?)?;
    let text = std::fs::read_to_string(fens).map_err(|e| format!("{fens}: {e}"))?;

    for fen in nonempty_lines(&text) {
        visit(
            network
                .evaluate_fen(fen, scale)
                .map_err(|e| format!("{fen}: {e}"))?,
        );
    }
    Ok(())
}

fn nonempty_lines(text: &str) -> impl Iterator<Item = &str> {
    text.lines().map(str::trim).filter(|line| !line.is_empty())
}

fn fit_scale(net: &str, fens: &str, centipawns: &str) -> Result<(), String> {
    let mut raw = Vec::new();
    visit_fen_scores(net, fens, SCALE, |score| raw.push(score))?;
    let text = std::fs::read_to_string(centipawns).map_err(|e| format!("{centipawns}: {e}"))?;
    let targets: Vec<f64> = nonempty_lines(&text)
        .map(|line| {
            line.parse::<f64>()
                .ok()
                .filter(|score| score.is_finite())
                .ok_or_else(|| format!("{centipawns}: invalid centipawn score '{line}'"))
        })
        .collect::<Result<_, _>>()?;
    let ScaleFit {
        k,
        scale,
        positions,
    } = scale_fit(&raw, &targets)?;
    println!(
        "positions {positions} of {} k {k:.4} scale {scale}",
        raw.len()
    );
    Ok(())
}

#[derive(Debug, PartialEq)]
struct ScaleFit {
    k: f64,
    scale: i32,
    positions: usize,
}

fn scale_fit(raw: &[i64], targets: &[f64]) -> Result<ScaleFit, String> {
    if raw.len() != targets.len() {
        return Err(format!(
            "{} FENs but {} target scores",
            raw.len(),
            targets.len()
        ));
    }

    let mut sum_products = 0.0;
    let mut sum_squares = 0.0;
    let mut positions = 0;
    for (&r, &t) in raw
        .iter()
        .zip(targets)
        .filter(|(_, t)| t.abs() <= MAX_FIT_TARGET_CP)
    {
        sum_products += r as f64 * t;
        sum_squares += t * t;
        positions += 1;
    }
    if positions == 0 {
        return Err(format!(
            "no positions with target scores within {MAX_FIT_TARGET_CP} centipawns of balance"
        ));
    }
    if sum_squares == 0.0 {
        return Err("need at least one nonzero target score to fit scale".to_string());
    }

    let k = sum_products / sum_squares;
    let scale = (f64::from(SCALE) / k).round_ties_even();
    if !(1.0..=f64::from(i32::MAX)).contains(&scale) {
        return Err(format!("invalid eval scale for k {k}"));
    }
    Ok(ScaleFit {
        k,
        scale: scale as i32,
        positions,
    })
}

fn sigmoid(value: f64) -> f64 {
    1.0 / (1.0 + (-value).exp())
}

fn loss_target(result: f64, score: f64, wdl: f64) -> f64 {
    wdl * result + (1.0 - wdl) * sigmoid(score / f64::from(SCALE))
}

fn loss(net: &str, data: &str, count: usize, wdl: f64) -> Result<(), String> {
    if count == 0 {
        return Err("--count must be a positive integer".to_string());
    }

    let network = Network::parse(&std::fs::read(net).map_err(|e| format!("{net}: {e}"))?)?;
    let file = File::open(data).map_err(|e| format!("{data}: {e}"))?;
    let mut reader = BufReader::new(file);
    let mut record = [0u8; sample::RECORD_SIZE];
    let scale = f64::from(SCALE);
    let mut sum = 0.0;
    for index in 1..=count {
        reader
            .read_exact(&mut record)
            .map_err(|e| format!("{data}: record {index}: {e}"))?;
        let board = sample::decode(&record);
        let prediction = sigmoid(network.evaluate_board(&board, SCALE) as f64 / scale);
        let target = loss_target(f64::from(board.result) / 2.0, f64::from(board.score), wdl);
        sum += (prediction - target).powi(2);
    }

    println!("{:.8}", sum / count as f64);
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::{
        DEFAULT_HIDDEN_SIZE, DEFAULT_LR_STEP, DEFAULT_SAMPLE_COUNT, DEFAULT_SUPERBATCHES,
        DEFAULT_WDL, SCALE, ScaleFit, loss_target, parse, scale_fit,
    };

    #[test]
    fn no_args_usage_lists_the_current_defaults() {
        let usage = parse(&[]).err().expect("expected usage with no arguments");
        for option in [
            format!("[--hidden {DEFAULT_HIDDEN_SIZE}]"),
            format!("[--superbatches {DEFAULT_SUPERBATCHES}]"),
            format!("[--lr-step {DEFAULT_LR_STEP}]"),
            format!("[--scale {SCALE}]"),
            format!("[--count {DEFAULT_SAMPLE_COUNT}]"),
            format!("(default {DEFAULT_WDL})"),
        ] {
            assert!(usage.contains(&option), "missing {option} in {usage}");
        }
    }

    #[test]
    fn weights_the_game_result_in_the_loss_target() {
        assert_eq!(loss_target(1.0, 0.0, 0.25), 0.625);
        assert_eq!(loss_target(1.0, 0.0, 0.75), 0.875);
    }

    #[test]
    fn fits_scale_through_origin_using_only_near_balance_targets() {
        assert_eq!(
            scale_fit(&[-600, 440, 1000, -1000], &[-200.0, 200.0, -201.0, 201.0]),
            Ok(ScaleFit {
                k: 2.6,
                scale: 154,
                positions: 2,
            })
        );
    }

    #[test]
    fn rejects_different_position_and_target_counts() {
        assert!(scale_fit(&[-6, 1], &[-2.0]).is_err());
    }
}
