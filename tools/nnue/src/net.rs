use std::str::FromStr;

use bullet::game::{formats::bulletformat::ChessBoard, inputs::Chess768, inputs::SparseInputType};

pub const DEFAULT_HIDDEN_SIZE: usize = 256;
pub const INPUT_COUNT: usize = 768;
pub const QA: i16 = 255;
pub const QB: i16 = 64;
pub const SCALE: i32 = 400;

const FILE_ALIGNMENT: usize = 64;
const BYTES_PER_HIDDEN: usize = 2 * (INPUT_COUNT + 1 + 2);

fn parameter_count(hidden: usize) -> usize {
    INPUT_COUNT * hidden + hidden + 2 * hidden + 1
}

fn file_length(hidden: usize) -> usize {
    (parameter_count(hidden) * 2).div_ceil(FILE_ALIGNMENT) * FILE_ALIGNMENT
}

fn hidden_size_for(length: usize) -> Option<usize> {
    let hidden = length / BYTES_PER_HIDDEN;
    (hidden > 0 && file_length(hidden) == length).then_some(hidden)
}

pub struct Network {
    hidden: usize,
    feature_weights: Vec<i16>,
    feature_bias: Vec<i16>,
    output_weights: Vec<i16>,
    output_bias: i16,
}

impl Network {
    pub fn parse(bytes: &[u8]) -> Result<Self, String> {
        let hidden = hidden_size_for(bytes.len()).ok_or_else(|| {
            format!(
                "{} bytes matches no hidden size; a quantised.bin is {BYTES_PER_HIDDEN} * hidden + 2 bytes padded to a multiple of {FILE_ALIGNMENT}, {} at hidden {DEFAULT_HIDDEN_SIZE}",
                bytes.len(),
                file_length(DEFAULT_HIDDEN_SIZE)
            )
        })?;

        let values: Vec<i16> = bytes
            .as_chunks::<2>()
            .0
            .iter()
            .take(parameter_count(hidden))
            .map(|&pair| i16::from_le_bytes(pair))
            .collect();
        let (feature_weights, rest) = values.split_at(INPUT_COUNT * hidden);
        let (feature_bias, rest) = rest.split_at(hidden);
        let (output_weights, rest) = rest.split_at(2 * hidden);

        Ok(Self {
            hidden,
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
        let row = &self.feature_weights[feature * self.hidden..(feature + 1) * self.hidden];
        for (value, weight) in accumulator.iter_mut().zip(row) {
            *value += weight;
        }
    }

    fn evaluate(&self, us: &[i16], them: &[i16], scale: i32) -> i64 {
        let (us_weights, them_weights) = self.output_weights.split_at(self.hidden);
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn file_length_matches_bullet_padding() {
        assert_eq!(file_length(128), 197_440);
        assert_eq!(file_length(256), 394_816);
        assert_eq!(file_length(512), 789_568);
    }

    #[test]
    fn hidden_size_round_trips_through_file_length() {
        for hidden in 1..=2048 {
            assert_eq!(hidden_size_for(file_length(hidden)), Some(hidden));
        }
    }

    #[test]
    fn rejects_unpadded_and_truncated_lengths() {
        assert_eq!(hidden_size_for(394_754), None);
        assert_eq!(hidden_size_for(197_440 - 2), None);
        assert_eq!(hidden_size_for(0), None);
    }
}
