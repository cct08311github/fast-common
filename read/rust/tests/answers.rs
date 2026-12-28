//! The same answers as the parser in C#, see `read/tests/AnswerTests.cs`.
use fast_read::{blocks, question, reached, read, run, Block, Cell, Encoding, Purpose, Run, Wrong};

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

/// Where a formula is taken from, "?" when nobody can tell.
fn from(cell: &Cell) -> String {
    if !cell.shared_formula {
        return String::new();
    }
    let Some((row, mut column)) = cell.taken_from else { return " <?".into() };
    let mut letters = String::new();
    while column > 0 {
        letters.insert(0, char::from(b'A' + ((column - 1) % 26) as u8));
        column = (column - 1) / 26;
    }
    format!(" <{letters}{row}")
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
                    let from = from(c);
                    format!(
                        "{}:{:?}{marks} f{} '{}' ={} ~{}{from}",
                        c.column, c.kind, c.format, c.value, c.formula, c.shown
                    )
                })
                .collect();
            format!("row {row} {} {}", number(*hidden), cells.join(" | "))
        }
        Block::Formats(list) => format!("formats {}", list.join(" | ")),
        Block::Part { read, size, sha256, name } => {
            let hash: String = sha256.iter().map(|b| format!("{b:02x}")).collect();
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
    let mut reader = read(Pieces(answer), Purpose::Show, || {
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
        let lines: Vec<_> = blocks(&answer, Purpose::Show, Some(0)).map(|b| line(&b.unwrap())).collect();
        assert_eq!(lines, case.lines);
        assert_eq!(streamed(&answer, Some(0)).as_ref(), Ok(&case.lines));
        for code in [None, Some(1)] {
            assert_eq!(blocks(&answer, Purpose::Show, code).collect::<Vec<_>>(), [Err(Wrong)]);
            assert_eq!(streamed(&answer, code), Err(Wrong));
        }
        for length in 0..answer.len() {
            assert_eq!(blocks(&answer[..length], Purpose::Show, Some(0)).last(), Some(Err(Wrong)));
            assert_eq!(streamed(&answer[..length], Some(0)), Err(Wrong));
        }
    }
}

#[test]
fn bad_answers() {
    for case in cases().bad {
        let answer = bytes(&case.answer);
        assert_eq!(blocks(&answer, Purpose::Show, Some(0)).last(), Some(Err(Wrong)), "{}", case.why);
        assert_eq!(streamed(&answer, Some(0)), Err(Wrong), "{}", case.why);
    }
}

#[test]
fn a_question() {
    assert_eq!(question(b"ab", Purpose::OnlyCells, Encoding::Big5).unwrap(), b"\x01\x02\x04\x00\x02\x00\x00\x00ab");
}

/// An answer of blocks: the kind of each and what is in it.
fn answer(blocks: impl IntoIterator<Item = (u8, Vec<u8>)>) -> Vec<u8> {
    let mut answer = vec![1, 1, 0, 0, 0, 1];
    for (kind, content) in blocks {
        answer.push(kind);
        answer.extend((content.len() as u32).to_le_bytes());
        answer.extend(content);
    }
    answer
}

fn is_right(answer: &[u8], purpose: Purpose) -> bool {
    let whole = blocks(answer, purpose, Some(0)).all(|b| b.is_ok());
    let mut reader = read(answer, purpose, || Some(0));
    let streamed = loop {
        match reader.next() {
            Ok(Some(_)) => {}
            Ok(None) => break true,
            Err(Wrong) => break false,
        }
    };
    assert_eq!(whole, streamed);
    whole
}

/// As `A_place_at_the_edge_of_a_sheet_is_accepted` in the tests in C#.
#[test]
fn a_place_at_the_edge_of_a_sheet_is_accepted() {
    for (row, column) in [(1u32, 1u32), (1_048_576, 16_384)] {
        // One row with one cell in the first column, which takes the formula "a" from that place.
        let mut cells =
            vec![1, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, b'a', 0, 0, 0, 0];
        cells.extend(row.to_le_bytes());
        cells.extend(column.to_le_bytes());
        let formats = (7, vec![1, 0, 0, 0, 0, 0, 0, 0]);
        let sheet = (3, vec![8, 0, 0, 0, 0, 0]);
        let answer = answer([(2, vec![3, 0, 0]), formats, sheet, (6, cells), (10, vec![1, 0, 0, 0, 0])]);
        let taken = blocks(&answer, Purpose::Show, Some(0)).find_map(|block| match block.unwrap() {
            Block::SheetRow { cells, .. } => cells[0].taken_from,
            _ => None,
        });
        assert_eq!(taken, Some((row, column)));
    }
}

/// The reader stops at the limits, but it may have been taken over.
#[test]
fn more_than_the_limits() {
    const END: [u8; 5] = [0, 4, 0, 0, 0];
    let book = || (2, vec![3, 0, 0]);
    let blocks = |count| {
        answer([book()].into_iter().chain((1..count).map(|_| (9, vec![5, 0, 0, 0, 0]))).chain([(10, END.into())]))
    };
    assert!(is_right(&blocks(3_000_000), Purpose::Show));
    // The most there is: the blocks of the limit and the last two.
    assert!(is_right(&blocks(3_000_001), Purpose::Show));
    assert!(!is_right(&blocks(3_000_002), Purpose::Show));
    assert!(is_right(&blocks(3_000_002), Purpose::OnlyCells));

    let note = |length: usize| (9, [vec![5], (length as u32).to_le_bytes().into(), vec![b'a'; length]].concat());
    let long =
        |count| answer([book()].into_iter().chain((0..count).map(|_| note(10_000_000))).chain([(10, END.into())]));
    assert!(is_right(&long(9), Purpose::Show));
    assert!(!is_right(&long(10), Purpose::Show));
    assert!(is_right(&long(10), Purpose::OnlyCells));

    let table = |cells: u32| (5, [vec![0], cells.to_le_bytes().into(), vec![0; 4 * cells as usize]].concat());
    assert!(is_right(&answer([book(), table(16_384), (10, END.into())]), Purpose::Show));
    assert!(!is_right(&answer([book(), table(16_385), (10, END.into())]), Purpose::Show));

    let row = |number: u32| {
        let cells = (1..=16_384u32).flat_map(|c| [c.to_le_bytes().as_slice(), &[0; 18]].concat());
        (6, [number.to_le_bytes().as_slice(), &[0, 0, 64, 0, 0]].concat().into_iter().chain(cells).collect())
    };
    let sheet = |rows| {
        let start = [book(), (7, vec![1, 0, 0, 0, 0, 0, 0, 0]), (3, vec![8, 0, 0, 0, 0, 0])];
        answer(start.into_iter().chain((1..=rows).map(row)).chain([(10, END.into())]))
    };
    assert!(is_right(&sheet(122), Purpose::Show));
    assert!(!is_right(&sheet(123), Purpose::Show));
    assert!(is_right(&sheet(123), Purpose::OnlyCells));

    // To the cell and to the byte.
    let part = |cells: u32| {
        let content = (1..=cells).flat_map(|c| [c.to_le_bytes().as_slice(), &[0; 18]].concat());
        (6, [123u32.to_le_bytes().as_slice(), &[0], &cells.to_le_bytes()].concat().into_iter().chain(content).collect())
    };
    let and = |cells| {
        let start = [book(), (7, vec![1, 0, 0, 0, 0, 0, 0, 0]), (3, vec![8, 0, 0, 0, 0, 0])];
        answer(start.into_iter().chain((1..=122).map(row)).chain([part(cells), (10, END.into())]))
    };
    assert!(is_right(&and(2_000_000 - 122 * 16_384), Purpose::Show));
    assert!(!is_right(&and(2_000_001 - 122 * 16_384), Purpose::Show));
    // Ready 6 bytes, the document 8, nine notes 10 each beyond their text, the last one and the end 10.
    let exactly = |bytes: usize| {
        let last = bytes - 6 - 8 - 9 * 10_000_010 - 10 - 10;
        let notes = (0..9).map(|_| note(10_000_000)).chain([note(last)]);
        answer([book()].into_iter().chain(notes).chain([(10, END.into())]))
    };
    assert!(is_right(&exactly(100_000_100), Purpose::Show));
    assert!(!is_right(&exactly(100_000_101), Purpose::Show));
}

/// As `Only_cells_come_from_a_workbook_alone` in the tests in C#.
#[test]
fn only_cells_come_from_a_workbook_alone() {
    let book = || (2, vec![3, 0, 0]);
    let end = || (10, vec![1, 0, 0, 0, 0]);
    let right = |blocks: Vec<(u8, Vec<u8>)>| is_right(&answer(blocks), Purpose::OnlyCells);
    assert!(right(vec![book(), (9, vec![5, 0, 0, 0, 0]), end()]));
    assert!(!right(vec![(2, vec![2, 0, 0]), end()]));
    assert!(!right(vec![(2, vec![1, 1, 0]), end()]));
    assert!(!right(vec![(2, vec![4, 0, 0]), end()]));
    assert!(!right(vec![book(), (8, vec![0; 45]), end()]));
    for kind in [1, 2, 3] {
        assert!(!right(vec![book(), (9, vec![kind, 0, 0, 0, 0]), end()]));
    }
}

/// As `Each_sheet_counts_its_rows_from_the_start` in the tests in C#.
#[test]
fn each_sheet_counts_its_rows_from_the_start() {
    let sheet = || (3, vec![8, 0, 0, 0, 0, 0]);
    let comments = (3, vec![6, 0, 0, 0, 0, 0]);
    let row = || (6, vec![1, 0, 0, 0, 0, 0, 0, 0, 0]);
    let paragraph = (4, vec![0; 7]);
    let all = [(2, vec![3, 0, 0]), sheet(), row(), comments, paragraph, sheet(), row(), (10, vec![1, 0, 0, 0, 0])];
    assert!(is_right(&answer(all), Purpose::Show));
}
