//! The same answers as the parser in C#, see `read/tests/AnswerTests.cs`.
use fast_read::{blocks, question, reached, read, run, Block, Encoding, Purpose, Run, Wrong};

#[derive(serde::Deserialize)]
struct Cases {
    good: Vec<Good>,
    bad: Vec<Bad>,
}

#[derive(serde::Deserialize)]
struct Good {
    answer: String,
    lines: Vec<String>,
}

#[derive(serde::Deserialize)]
struct Bad {
    why: String,
    answer: String,
}

fn cases() -> Cases {
    serde_json::from_str(include_str!("../../cases/answers.json")).unwrap()
}

fn bytes(hex: &str) -> Vec<u8> {
    (0..hex.len()).step_by(2).map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap()).collect()
}

fn names<T: Copy + Into<u64>>(marks: T, all: &[&str]) -> String {
    let marks = marks.into();
    let set: Vec<_> = all.iter().enumerate().filter(|(i, _)| marks >> i & 1 != 0).map(|(_, name)| *name).collect();
    if set.is_empty() {
        "None".into()
    } else {
        set.join(", ")
    }
}

fn runs(runs: &[Run]) -> String {
    const NAMES: [&str; 7] = ["Inserted", "Deleted", "Hidden", "FieldCode", "LinkTarget", "Unreadable", "Reference"];
    assert_eq!(1 << 6, run::REFERENCE);
    runs.iter()
        .map(|r| if r.marks == 0 { r.text.into() } else { format!("<{}:{}>", names(r.marks, &NAMES), r.text) })
        .collect()
}

/// As `Blocks.Line` in the tests in C#.
fn line(block: &Block) -> String {
    let number = |b: bool| u8::from(b);
    match block {
        Block::Document { kind, encoding, byte_order_mark, guessed, from_1904 } => format!(
            "document {kind:?} {} {}",
            *encoding as u8,
            number(*byte_order_mark) + 2 * number(*guessed) + 4 * number(*from_1904)
        ),
        Block::Section { kind, hidden, very_hidden, name } => {
            format!("{kind:?} {} {name}", number(*hidden) + number(*very_hidden)).trim_end_matches(' ').into()
        }
        Block::Paragraph { level, depth, end, runs: all } => {
            format!("p{level}.{depth}.{} {}", *end as u8, runs(all)).trim_end_matches(' ').into()
        }
        Block::TableRow { first, cells } => {
            format!("tr{} {}", number(*first), cells.iter().map(|c| runs(c)).collect::<Vec<_>>().join(" | "))
        }
        Block::SheetRow { number: row, hidden, cells } => {
            let cells: Vec<_> = cells
                .iter()
                .map(|c| {
                    let marks = number(c.hidden_column) + 2 * number(c.shared_formula);
                    format!("{}:{:?}{marks} f{} '{}' ={} ~{}", c.column, c.kind, c.format, c.value, c.formula, c.shown)
                })
                .collect();
            format!("row {row} {} {}", number(*hidden), cells.join(" | "))
        }
        Block::Formats(list) => format!("formats {}", list.join(" | ")),
        Block::Part { read, size, sha256, name } => {
            let hash: String = sha256[..4].iter().map(|b| format!("{b:02x}")).collect();
            format!("part {} {size} {hash} {name}", number(*read))
        }
        Block::Note { kind, text } => format!("{kind:?} {text}"),
        Block::Refused(reason) => format!("refused {reason:?}"),
        Block::End { complete, reached } => {
            assert_eq!(1 << 4, reached::CELLS);
            let limits = names(*reached, &["SharedTexts", "Answer", "Blocks", "Text", "Cells"]);
            format!("end {} {limits}", number(*complete))
        }
    }
}

/// The lines of an answer that comes in small pieces, up to the first thing that is wrong.
fn streamed(answer: &[u8], code: Option<u32>) -> Result<Vec<String>, Wrong> {
    struct Pieces<'a>(&'a [u8]);
    impl std::io::Read for Pieces<'_> {
        fn read(&mut self, target: &mut [u8]) -> std::io::Result<usize> {
            let most = target.len().min(3);
            self.0.read(&mut target[..most])
        }
    }
    let mut asked = 0;
    let mut reader = read(Pieces(answer), || {
        asked += 1;
        code
    });
    let mut lines = Vec::new();
    let result = loop {
        match reader.next() {
            Ok(Some(block)) => lines.push(line(&block)),
            Ok(None) => break Ok(lines),
            Err(wrong) => {
                assert_eq!(reader.next(), Err(Wrong));
                break Err(wrong);
            }
        }
    };
    drop(reader);
    assert!(asked <= 1);
    result
}

#[test]
fn good_answers() {
    for case in cases().good {
        let answer = bytes(&case.answer);
        let lines: Vec<_> = blocks(&answer, Some(0)).map(|b| line(&b.unwrap())).collect();
        assert_eq!(lines, case.lines);
        assert_eq!(streamed(&answer, Some(0)).as_ref(), Ok(&case.lines));
        for code in [None, Some(1)] {
            assert_eq!(blocks(&answer, code).collect::<Vec<_>>(), [Err(Wrong)]);
            assert_eq!(streamed(&answer, code), Err(Wrong));
        }
        for length in 0..answer.len() {
            assert_eq!(blocks(&answer[..length], Some(0)).last(), Some(Err(Wrong)));
            assert_eq!(streamed(&answer[..length], Some(0)), Err(Wrong));
        }
    }
}

#[test]
fn bad_answers() {
    for case in cases().bad {
        let answer = bytes(&case.answer);
        assert_eq!(blocks(&answer, Some(0)).last(), Some(Err(Wrong)), "{}", case.why);
        assert_eq!(streamed(&answer, Some(0)), Err(Wrong), "{}", case.why);
    }
}

#[test]
fn a_question() {
    assert_eq!(question(b"ab", Purpose::OnlyCells, Encoding::Big5).unwrap(), b"\x01\x02\x04\x00\x02\x00\x00\x00ab");
}
