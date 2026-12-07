use std::str::FromStr;

use bullet::game::{formats::bulletformat::ChessBoard, inputs::Chess768, inputs::SparseInputType};

pub const HIDDEN_SIZE: usize = 128;
pub const INPUT_COUNT: usize = 768;
pub const QA: i16 = 255;
pub const QB: i16 = 64;
pub const SCALE: i32 = 400;
pub const FILE_LENGTH: usize = 197_440;

const PARAMETER_COUNT: usize = INPUT_COUNT * HIDDEN_SIZE + HIDDEN_SIZE + 2 * HIDDEN_SIZE + 1;

pub struct Network {
    feature_weights: Vec<i16>,
    feature_bias: Vec<i16>,
    output_weights: Vec<i16>,
    output_bias: i16,
}

impl Network {
    pub fn parse(bytes: &[u8]) -> Result<Self, String> {
        if bytes.len() != FILE_LENGTH {
            return Err(format!(
                "expected a {FILE_LENGTH}-byte quantised.bin, got {} bytes",
                bytes.len()
            ));
        }

        let values: Vec<i16> = bytes
            .as_chunks::<2>()
            .0
            .iter()
            .take(PARAMETER_COUNT)
            .map(|&pair| i16::from_le_bytes(pair))
            .collect();
        let (feature_weights, rest) = values.split_at(INPUT_COUNT * HIDDEN_SIZE);
        let (feature_bias, rest) = rest.split_at(HIDDEN_SIZE);
        let (output_weights, rest) = rest.split_at(2 * HIDDEN_SIZE);

        Ok(Self {
            feature_weights: feature_weights.to_vec(),
            feature_bias: feature_bias.to_vec(),
            output_weights: output_weights.to_vec(),
            output_bias: rest[0],
        })
    }

    pub fn evaluate_fen(&self, fen: &str, scale: i32) -> Result<i64, String> {
        let board = ChessBoard::from_str(&format!("{fen} | 0 | 0.5"))?;

        let mut us = self.feature_bias.clone();
        let mut them = self.feature_bias.clone();
        Chess768.map_features(&board, |stm, ntm| {
            self.add_feature(&mut us, stm);
            self.add_feature(&mut them, ntm);
        });

        Ok(self.evaluate(&us, &them, scale))
    }

    fn add_feature(&self, accumulator: &mut [i16], feature: usize) {
        let row = &self.feature_weights[feature * HIDDEN_SIZE..(feature + 1) * HIDDEN_SIZE];
        for (value, weight) in accumulator.iter_mut().zip(row) {
            *value += weight;
        }
    }

    fn evaluate(&self, us: &[i16], them: &[i16], scale: i32) -> i64 {
        let (us_weights, them_weights) = self.output_weights.split_at(HIDDEN_SIZE);
        let sum: i32 = us
            .iter()
            .zip(us_weights)
            .chain(them.iter().zip(them_weights))
            .map(|(&x, &w)| screlu(x) * i32::from(w))
            .sum();

        (i64::from(sum / i32::from(QA)) + i64::from(self.output_bias)) * i64::from(scale)
            / (i64::from(QA) * i64::from(QB))
    }
}

fn screlu(x: i16) -> i32 {
    let clamped = i32::from(x).clamp(0, i32::from(QA));
    clamped * clamped
}
