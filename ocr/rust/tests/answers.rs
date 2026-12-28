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

// The table of SPEC.md, section 1, for a picture of 400 × 100: far is 1,000.

/// A line by its x, y, width, height, angle and sure, and by the text, start and end of each character.
type Sent<'a> = ([f64; 6], Vec<(&'a [u8], f64, f64)>);

const SOME: [f64; 6] = [-1.5, 2.0, 300.0, 20.0, 0.25, 0.75];

fn sent((values, characters): &Sent) -> Vec<u8> {
    let mut answer = vec![1];
    answer.extend(1u32.to_le_bytes());
    answer.extend(values.iter().flat_map(|v| v.to_le_bytes()));
    answer.extend((characters.len() as u32).to_le_bytes());
    for (text, start, end) in characters {
        answer.push(text.len().try_into().unwrap());
        answer.extend(*text);
        answer.extend(start.to_le_bytes());
        answer.extend(end.to_le_bytes());
    }
    answer
}

fn refused(answer: &[u8]) {
    assert_eq!(lines(answer, 400, 100), Err(Wrong));
}

#[test]
fn every_value_has_its_range() {
    let with = |place: usize, v: f64| {
        let mut line: Sent = (SOME, vec![(b"a", 0.0, 1.0)]);
        match place {
            0..6 => line.0[place] = v,
            6 => line.1[0] = (b"a", v, 1000.0),
            _ => line.1[0] = (b"a", 10.0, v),
        }
        sent(&line)
    };
    let ranges = [
        (-1000.0, 1000.0),
        (-1000.0, 1000.0),
        (0.0, 1000.0),
        (0.0, 1000.0),
        (-7.0, 7.0),
        (0.0, 1.0),
        (0.0, 1000.0),
        (10.0, 1000.0),
    ];
    for (place, (least, most)) in ranges.into_iter().enumerate() {
        let (least, most): (f64, f64) = (least, most);
        for value in [least, least.next_up(), most.next_down(), most] {
            assert_eq!(lines(&with(place, value), 400, 100).map(|l| l.len()), Ok(1), "{place} {value}");
        }
        for value in [least.next_down(), most.next_up(), f64::NAN, f64::NEG_INFINITY, f64::INFINITY] {
            assert_eq!(lines(&with(place, value), 400, 100), Err(Wrong), "{place} {value}");
        }
    }
}

#[test]
fn a_character_is_1_to_255_bytes_of_utf_8() {
    let longest = [b'a'; 255];
    let answer = sent(&(SOME, vec![(&longest, 0.0, 1.0)]));
    assert_eq!(lines(&answer, 400, 100).unwrap()[0].text().as_bytes(), longest);
    refused(&sent(&(SOME, vec![(b"", 0.0, 1.0)])));
    let mut answer = sent(&(SOME, vec![(b"a", 0.0, 1.0)]));
    // The byte of the text: after version, lines, six values, characters and length.
    answer[1 + 4 + 6 * 8 + 4 + 1] = 0xff;
    refused(&answer);
}

#[test]
fn no_more_lines_or_characters_than_allowed_or_than_were_sent() {
    // Zeros are a line that is in every range and has no characters.
    let many = |claimed: u32, sent: usize| {
        let mut answer = vec![0; 1 + 4 + sent * (6 * 8 + 4)];
        answer[0] = 1;
        answer[1..5].copy_from_slice(&claimed.to_le_bytes());
        answer
    };
    assert_eq!(lines(&many(3000, 3000), 400, 100).map(|l| l.len()), Ok(3000));
    refused(&many(3001, 3001));
    refused(&many(3001, 1));
    refused(&many(3000, 2999));

    let of = |characters: usize| sent(&(SOME, vec![(b"a".as_slice(), 0.0, 1.0); characters]));
    assert_eq!(lines(&of(10_000), 400, 100).unwrap()[0].characters.len(), 10_000);
    refused(&of(10_001));
    for claimed in [2, 10_000, 10_001, u32::MAX] {
        let mut answer = of(1);
        answer[1 + 4 + 6 * 8..][..4].copy_from_slice(&claimed.to_le_bytes());
        refused(&answer);
    }
}
