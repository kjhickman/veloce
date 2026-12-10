use std::str::FromStr;

use bullet::game::{
    formats::bulletformat::ChessBoard,
    inputs::{ChessBucketsMirrored, SparseInputType, get_num_buckets},
    outputs::{MaterialCount, OutputBuckets},
};

pub const DEFAULT_HIDDEN_SIZE: usize = 1024;
pub const CHESS768_COUNT: usize = 768;
pub const INPUT_BUCKETS: usize = get_num_buckets(&INPUT_BUCKET_LAYOUT);
pub const INPUT_COUNT: usize = CHESS768_COUNT * INPUT_BUCKETS;
pub const OUTPUT_BUCKETS: usize = 8;
pub const QA: i16 = 255;
pub const QB: i16 = 64;
pub const SCALE: i32 = 400;

#[rustfmt::skip]
const INPUT_BUCKET_LAYOUT: [usize; 32] = [
    0, 1, 2, 3,
    4, 4, 5, 5,
    6, 6, 6, 6,
    7, 7, 7, 7,
    8, 8, 8, 8,
    8, 8, 8, 8,
    9, 9, 9, 9,
    9, 9, 9, 9,
];

const _: () = assert!(INPUT_BUCKETS > 1);

const FILE_ALIGNMENT: usize = 64;
const BYTES_PER_HIDDEN: usize = 2 * (INPUT_COUNT + 1 + 2 * OUTPUT_BUCKETS);

pub fn inputs() -> ChessBucketsMirrored {
    ChessBucketsMirrored::new(INPUT_BUCKET_LAYOUT)
}

fn parameter_count(hidden: usize) -> usize {
    BYTES_PER_HIDDEN / 2 * hidden + OUTPUT_BUCKETS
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
    output_biases: [i16; OUTPUT_BUCKETS],
}

impl Network {
    pub fn parse(bytes: &[u8]) -> Result<Self, String> {
        let hidden = hidden_size_for(bytes.len()).ok_or_else(|| {
            format!(
                "{} bytes matches no hidden size; a quantised.bin is {BYTES_PER_HIDDEN} * hidden + {} bytes padded to a multiple of {FILE_ALIGNMENT}, {} at hidden {DEFAULT_HIDDEN_SIZE}",
                bytes.len(),
                2 * OUTPUT_BUCKETS,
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
        let (output_weights, output_biases) = rest.split_at(2 * hidden * OUTPUT_BUCKETS);

        Ok(Self {
            hidden,
            feature_weights: feature_weights.to_vec(),
            feature_bias: feature_bias.to_vec(),
            output_weights: output_weights.to_vec(),
            output_biases: output_biases.try_into().unwrap(),
        })
    }

    pub fn evaluate_fen(&self, fen: &str, scale: i32) -> Result<i64, String> {
        let board = ChessBoard::from_str(&format!("{fen} | 0 | 0.5"))?;
        Ok(self.evaluate_board(&board, scale))
    }

    pub fn evaluate_board(&self, board: &ChessBoard, scale: i32) -> i64 {
        let mut us = self.feature_bias.clone();
        let mut them = self.feature_bias.clone();
        inputs().map_features(board, |stm, ntm| {
            self.add_feature(&mut us, stm);
            self.add_feature(&mut them, ntm);
        });

        let bucket = usize::from(MaterialCount::<OUTPUT_BUCKETS>.bucket(board));
        self.evaluate(&us, &them, bucket, scale)
    }

    fn add_feature(&self, accumulator: &mut [i16], feature: usize) {
        let row = &self.feature_weights[feature * self.hidden..(feature + 1) * self.hidden];
        for (value, weight) in accumulator.iter_mut().zip(row) {
            *value = value.wrapping_add(*weight);
        }
    }

    fn evaluate(&self, us: &[i16], them: &[i16], bucket: usize, scale: i32) -> i64 {
        let offset = bucket * 2 * self.hidden;
        let (us_weights, them_weights) =
            self.output_weights[offset..offset + 2 * self.hidden].split_at(self.hidden);
        let sum: i64 = us
            .iter()
            .zip(us_weights)
            .chain(them.iter().zip(them_weights))
            .map(|(&x, &w)| i64::from(screlu(x) * i32::from(w)))
            .sum();

        (sum / i64::from(QA) + i64::from(self.output_biases[bucket])) * i64::from(scale)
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
    fn mirrored_features_match_engine_feature_table() {
        let input = inputs();
        for (fen, expected) in [
            ("3k4/8/8/8/8/8/4P3/3K4 w - - 0 1", (2316, 2740)),
            ("4k3/8/8/8/8/8/4P3/4K3 w - - 0 1", (2315, 2739)),
            ("4k3/8/8/8/8/8/4P3/4K3 b - - 0 1", (2739, 2315)),
            ("2k5/8/8/8/8/8/8/K5N1 w - - 0 1", (70, 2046)),
            ("2k5/8/8/8/8/8/6K1/6N1 w - - 0 1", (3137, 2046)),
            ("2k5/8/8/8/2K5/8/8/6N1 w - - 0 1", (5446, 2046)),
            ("3qk3/8/8/8/8/8/8/4K3 w - - 0 1", (3004, 2564)),
            ("4k3/8/8/8/8/8/8/K7 w - - 0 1", (764, 2627)),
        ] {
            assert_mapped_pair(input, fen, expected);
        }
    }

    #[test]
    fn synthetic_layout_uses_each_kings_own_rank() {
        let mut layout = [3; 32];
        layout[..8].copy_from_slice(&[0, 0, 1, 1, 2, 2, 2, 2]);
        let input = ChessBucketsMirrored::new(layout);
        for (fen, expected) in [
            ("3k4/8/8/8/8/8/4P3/K7 w - - 0 1", (12, 1204)),
            ("3k4/8/8/8/8/8/4P3/7K w - - 0 1", (11, 1204)),
            ("3k4/8/8/8/8/8/4P3/3K4 w - - 0 1", (780, 1204)),
            ("3k4/8/8/8/8/8/4P3/4K3 w - - 0 1", (779, 1204)),
            ("2k5/8/8/8/8/8/4P3/2K5 w - - 0 1", (780, 1204)),
            ("2k5/8/8/8/8/8/2K1P3/8 w - - 0 1", (1548, 1204)),
            ("2k5/4p3/8/8/8/8/8/K7 w - - 0 1", (436, 780)),
            ("8/4p3/8/8/8/8/8/K1k5 w - - 0 1", (436, 2316)),
        ] {
            assert_mapped_pair(input, fen, expected);
        }
    }

    fn assert_mapped_pair(input: ChessBucketsMirrored, fen: &str, expected: (usize, usize)) {
        let board = ChessBoard::from_str(&format!("{fen} | 0 | 0.5")).unwrap();
        let mut matched = false;
        input.map_features(&board, |stm, ntm| matched |= (stm, ntm) == expected);
        assert!(matched, "{fen} did not map a piece to {expected:?}");
    }

    #[test]
    fn file_length_matches_bullet_padding() {
        assert_eq!(file_length(128), 1_970_496);
        assert_eq!(file_length(256), 3_940_928);
        assert_eq!(file_length(512), 7_881_792);
        assert_eq!(file_length(1024), 15_763_520);
    }

    #[test]
    fn hidden_size_round_trips_through_file_length() {
        for hidden in 1..=2048 {
            assert_eq!(hidden_size_for(file_length(hidden)), Some(hidden));
        }
    }

    #[test]
    fn rejects_unpadded_and_truncated_lengths() {
        assert_eq!(hidden_size_for(3_940_880), None);
        assert_eq!(hidden_size_for(1_970_496 - 2), None);
        assert_eq!(hidden_size_for(1_581_632), None);
        assert_eq!(hidden_size_for(401_984), None);
        assert_eq!(hidden_size_for(394_816), None);
        assert_eq!(hidden_size_for(0), None);
    }
}
