mod net;
mod sample;
mod train;

use std::{collections::HashMap, process::ExitCode};

use net::{DEFAULT_HIDDEN_SIZE, Network, SCALE};

const USAGE: &str = "usage:
  nnue train --data <file> --id <name> [--hidden 128] [--superbatches 40] [--lr-step 18]
  nnue eval --net <file> --fens <file> [--scale 400]
  nnue sample --data <file> --count N";

enum Command {
    Train {
        data: String,
        id: String,
        hidden: usize,
        superbatches: usize,
        lr_step: usize,
    },
    Eval {
        net: String,
        fens: String,
        scale: i32,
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
        } => {
            train::run(&data, &id, hidden, superbatches, lr_step);
            Ok(())
        }
        Command::Eval { net, fens, scale } => eval(&net, &fens, scale),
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
    let (name, rest) = args.split_first().ok_or(USAGE)?;
    let mut flags = Flags::parse(rest)?;

    let command = match name.as_str() {
        "train" => Command::Train {
            data: flags.required("data")?,
            id: flags.required("id")?,
            hidden: flags.number("hidden", DEFAULT_HIDDEN_SIZE)?,
            superbatches: flags.number("superbatches", 40)?,
            lr_step: flags.number("lr-step", 18)?,
        },
        "eval" => Command::Eval {
            net: flags.required("net")?,
            fens: flags.required("fens")?,
            scale: flags.number("scale", SCALE)?,
        },
        "sample" => Command::Sample {
            data: flags.required("data")?,
            count: flags.number("count", 20)?,
        },
        _ => return Err(format!("unknown command '{name}'\n{USAGE}")),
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
                .ok_or_else(|| format!("expected a --flag, got '{}'\n{USAGE}", pair[0]))?;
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
            .ok_or_else(|| format!("missing --{name}\n{USAGE}"))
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
            Some(name) => Err(format!("unknown flag --{name}\n{USAGE}")),
            None => Ok(()),
        }
    }
}

fn eval(net: &str, fens: &str, scale: i32) -> Result<(), String> {
    let network = Network::parse(&std::fs::read(net).map_err(|e| format!("{net}: {e}"))?)?;
    let text = std::fs::read_to_string(fens).map_err(|e| format!("{fens}: {e}"))?;

    for fen in text.lines().map(str::trim).filter(|line| !line.is_empty()) {
        println!(
            "{}",
            network
                .evaluate_fen(fen, scale)
                .map_err(|e| format!("{fen}: {e}"))?
        );
    }

    Ok(())
}
