use std::{
    fs::File,
    io::{BufReader, Read},
};

use bullet::game::formats::bulletformat::ChessBoard;

pub const RECORD_SIZE: usize = 32;
const PIECE_LETTERS: [u8; 6] = *b"PNBRQK";

pub fn run(data: &str, count: usize) -> Result<(), String> {
    let file = File::open(data).map_err(|e| format!("{data}: {e}"))?;
    let mut reader = BufReader::new(file);
    let mut record = [0u8; RECORD_SIZE];

    for _ in 0..count {
        match reader.read_exact(&mut record) {
            Ok(()) => println!("{}", describe(&decode(&record))),
            Err(e) if e.kind() == std::io::ErrorKind::UnexpectedEof => break,
            Err(e) => return Err(format!("{data}: {e}")),
        }
    }

    Ok(())
}

pub fn decode(record: &[u8; RECORD_SIZE]) -> ChessBoard {
    ChessBoard {
        occ: u64::from_le_bytes(record[0..8].try_into().unwrap()),
        pcs: record[8..24].try_into().unwrap(),
        score: i16::from_le_bytes([record[24], record[25]]),
        result: record[26],
        ksq: record[27],
        opp_ksq: record[28],
        extra: [record[29], record[30], record[31]],
    }
}

fn describe(board: &ChessBoard) -> String {
    let mut squares = [None; 64];
    for (piece, square) in *board {
        let letter = PIECE_LETTERS[usize::from(piece & 7)];
        squares[usize::from(square)] = Some(if piece & 8 == 0 {
            letter
        } else {
            letter.to_ascii_lowercase()
        });
    }

    let ranks: Vec<String> = (0..8)
        .rev()
        .map(|rank| fen_rank(&squares[rank * 8..rank * 8 + 8]))
        .collect();
    let result = match board.result {
        2 => "1.0",
        1 => "0.5",
        _ => "0.0",
    };

    format!("{} w - - 0 1 | {} | {result}", ranks.join("/"), board.score)
}

fn fen_rank(squares: &[Option<u8>]) -> String {
    let mut text = String::new();
    let mut empty = 0;
    for square in squares {
        match square {
            Some(letter) => {
                if empty > 0 {
                    text.push(char::from(b'0' + empty));
                    empty = 0;
                }
                text.push(char::from(*letter));
            }
            None => empty += 1,
        }
    }
    if empty > 0 {
        text.push(char::from(b'0' + empty));
    }
    text
}
