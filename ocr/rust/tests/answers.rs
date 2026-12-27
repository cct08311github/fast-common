//! The case is written by the tests in C#, for a picture of 400 × 100.
use fast_ocr::{head, lines, Character, Line, Wrong};

fn answer() -> Vec<u8> {
    let digits: String = include_str!("../../cases/answer.hex").split_whitespace().collect();
    (0..digits.len()).step_by(2).map(|i| u8::from_str_radix(&digits[i..i + 2], 16).unwrap()).collect()
}

#[test]
fn the_same_as_in_c_sharp() {
    let line = Line {
        x: -1.5,
        y: 2.0,
        width: 300.0,
        height: 20.0,
        angle: 0.25,
        sure: 0.75,
        characters: vec![
            Character { text: "臺", start: 0.0, end: 20.0 },
            Character { text: "𠮷", start: 20.0, end: 40.5 },
            Character { text: " ", start: 40.5, end: 41.0 },
        ],
    };
    assert_eq!(line.text(), "臺𠮷 ");
    let without = Line { characters: vec![], ..line.clone() };
    assert_eq!(lines(&answer(), 400, 100), Ok(vec![line, without]));
}

#[test]
fn anything_else_is_wrong() {
    let whole = answer();
    for length in 0..whole.len() {
        assert_eq!(lines(&whole[..length], 400, 100), Err(Wrong), "{length}");
    }
    assert_eq!(lines(&[whole.as_slice(), &[0]].concat(), 400, 100), Err(Wrong));
    // The line is longer than this picture can have.
    assert_eq!(lines(&whole, 40, 40), Err(Wrong));
    assert_eq!(lines(&[1, 255, 255, 255, 255], 400, 100), Err(Wrong));
    let with = |place: usize, bytes: &[u8]| {
        let mut answer = whole.clone();
        answer[place..place + bytes.len()].copy_from_slice(bytes);
        lines(&answer, 400, 100).map(|_| ())
    };
    const LINE: usize = 5;
    assert_eq!(with(LINE, &1f64.to_le_bytes()), Ok(()));
    for (place, value) in [(0, f64::NAN), (0, 1e6), (2, f64::INFINITY), (3, -1.0), (5, 1.1)] {
        assert_eq!(with(LINE + place * 8, &value.to_le_bytes()), Err(Wrong), "{place} {value}");
    }
    assert_eq!(with(0, &[2]), Err(Wrong));
    // The first byte of the first character.
    assert_eq!(with(LINE + 6 * 8 + 4 + 1, &[0xff]), Err(Wrong));
}

#[test]
fn sizes() {
    assert_eq!(head(300, 2), Some([44, 1, 0, 0, 2, 0, 0, 0]));
    assert!(head(10_000, 2500).is_some());
    for (width, height) in [(0, 1), (1, 0), (10_001, 1), (10_000, 2501), (u32::MAX, u32::MAX)] {
        assert_eq!(head(width, height), None);
    }
}
