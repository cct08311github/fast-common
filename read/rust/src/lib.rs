//! What a program sends to FastRead, and what comes back (`read/SPEC.md`). The texts are not copied: a workbook can have
//! millions of them.
#![forbid(unsafe_code)]
use std::fmt;
use std::io::Read;

pub const MOST_INPUT: usize = 200_000_000;
const BLOCK_HEAD: usize = 5;
const LONGEST_BLOCK: usize = 32 << 20;
/// The widest limit for an answer, and room for its last blocks.
const MOST_ANSWER: u64 = 2_000_001_000;

/// What a document is read for.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u8)]
pub enum Purpose {
    Show = 1,
    /// Only the cells of a workbook, with wide limits.
    OnlyCells = 2,
}

/// Defines a number of the format: only the listed values are possible.
macro_rules! numbers {
    ($(#[$about:meta])* $name:ident { $($value:literal $variant:ident),* }) => {
        $(#[$about])*
        #[derive(Clone, Copy, Debug, PartialEq, Eq)]
        #[repr(u8)]
        pub enum $name { $($variant = $value),* }

        impl $name {
            fn from(number: u8) -> Result<Self, Wrong> {
                match number { $($value => Ok(Self::$variant),)* _ => Err(Wrong) }
            }
        }
    };
}

numbers!(Encoding { 0 None, 1 Utf8, 2 Utf16, 3 Utf16BigEndian, 4 Big5, 5 Gb18030 });
numbers!(DocumentKind { 1 Text, 2 Word, 3 Workbook, 4 Slides });
numbers!(SectionKind {
    1 Body, 2 Header, 3 Footer, 4 Footnotes, 5 Endnotes, 6 Comments, 7 TextBox, 8 Sheet, 9 Slide, 10 SlideNotes
});
numbers!(LineEnd { 0 None, 1 Lf, 2 CrLf, 3 Cr });
numbers!(NoteKind { 1 Outside, 2 Macros, 3 Embedded, 4 Joined, 5 Name });
numbers!(CellKind { 0 Empty, 1 Number, 2 Text, 3 Truth, 4 Error, 5 Date });
numbers!(
    /// Why a document is not read.
    Refusal { 1 Damaged, 2 Locked, 3 Unknown, 4 TooLarge }
);

/// Marks of a run, which can come together.
pub mod run {
    pub const INSERTED: u16 = 1;
    pub const DELETED: u16 = 2;
    pub const HIDDEN: u16 = 4;
    pub const FIELD_CODE: u16 = 8;
    pub const LINK_TARGET: u16 = 16;
    pub const UNREADABLE: u16 = 32;
    pub const REFERENCE: u16 = 64;
}

/// Limits that make an answer incomplete.
pub mod reached {
    pub const SHARED_TEXTS: u32 = 1;
    pub const ANSWER: u32 = 2;
    pub const BLOCKS: u32 = 4;
    pub const TEXT: u32 = 8;
    pub const CELLS: u32 = 16;
}

/// The answer does not follow the format. Nothing that came before may be used to call two documents equal.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Wrong;

impl fmt::Display for Wrong {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("the answer of the reader does not follow its format")
    }
}

impl std::error::Error for Wrong {}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Run<'a> {
    pub marks: u16,
    pub text: &'a str,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Cell<'a> {
    /// From 1.
    pub column: u32,
    pub kind: CellKind,
    pub hidden_column: bool,
    /// The formula is taken from another cell.
    pub shared_formula: bool,
    /// An index into the last `Formats`, which is checked. Without any formats it is 0.
    pub format: usize,
    pub value: &'a str,
    pub formula: &'a str,
    /// Empty when `value` is shown as it is. Never compare this.
    pub shown: &'a str,
}

/// One block of the answer. All of it comes from the document and is as untrusted as that.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Block<'a> {
    Document {
        kind: DocumentKind,
        encoding: Encoding,
        byte_order_mark: bool,
        guessed: bool,
        from_1904: bool,
    },
    Section {
        kind: SectionKind,
        hidden: bool,
        very_hidden: bool,
        name: &'a str,
    },
    Paragraph {
        level: u8,
        depth: u8,
        end: LineEnd,
        runs: Vec<Run<'a>>,
    },
    TableRow {
        first: bool,
        cells: Vec<Vec<Run<'a>>>,
    },
    SheetRow {
        number: u32,
        hidden: bool,
        cells: Vec<Cell<'a>>,
    },
    Formats(Vec<&'a str>),
    Part {
        read: bool,
        size: u64,
        sha256: &'a [u8],
        name: &'a str,
    },
    Note {
        kind: NoteKind,
        text: &'a str,
    },
    Refused(Refusal),
    /// Always the last one. Only a complete answer says anything about two documents being equal.
    End {
        complete: bool,
        reached: u32,
    },
}

/// The input for one document. None when it is too large.
pub fn question(document: &[u8], purpose: Purpose, encoding: Encoding) -> Option<Vec<u8>> {
    let length = u32::try_from(document.len()).ok().filter(|_| document.len() <= MOST_INPUT)?;
    let mut input = Vec::with_capacity(8 + document.len());
    input.extend([1, purpose as u8, encoding as u8, 0]);
    input.extend(length.to_le_bytes());
    input.extend(document);
    Some(input)
}

/// The blocks after "ready". Go through all of them: only then is it known that the whole answer is right.
/// `exit_code` is that of the reader, or None when it was ended.
pub fn blocks(answer: &[u8], exit_code: Option<u32>) -> Blocks<'_> {
    let mut blocks = Blocks { rest: answer, order: Order::new() };
    let ready = blocks.next_block();
    if exit_code != Some(0) || ready != Ok(None) {
        blocks.order.place = Place::Wrong;
    }
    blocks
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum Place {
    Start,
    Inside,
    Refused,
    /// The next answer is an error, and then nothing.
    Wrong,
    Over,
}

/// What has come so far, as far as it says what may come next.
struct Order {
    formats: usize,
    place: Place,
}

pub struct Blocks<'a> {
    rest: &'a [u8],
    order: Order,
}

impl<'a> Iterator for Blocks<'a> {
    type Item = Result<Block<'a>, Wrong>;

    fn next(&mut self) -> Option<Self::Item> {
        let result = match self.order.place {
            Place::Over => return None,
            Place::Wrong => Err(Wrong),
            _ => self.next_block().and_then(|block| {
                let block = block.ok_or(Wrong)?;
                self.order.check(&block)?;
                if matches!(block, Block::End { .. }) && !self.rest.is_empty() {
                    return Err(Wrong);
                }
                Ok(block)
            }),
        };
        if result.is_err() {
            self.order.place = Place::Over;
        }
        Some(result)
    }
}

impl Order {
    const fn new() -> Self {
        Self { formats: 0, place: Place::Start }
    }

    fn check(&mut self, block: &Block) -> Result<(), Wrong> {
        self.place = match (block, self.place) {
            (Block::Refused(_), Place::Start | Place::Inside) => Place::Refused,
            (Block::Document { .. }, Place::Start) => Place::Inside,
            (Block::End { complete, reached }, place) => {
                let may_be_complete = place == Place::Inside && *reached == 0;
                if *complete && !may_be_complete {
                    return Err(Wrong);
                }
                Place::Over
            }
            (Block::Document { .. }, _) => return Err(Wrong),
            (_, Place::Inside) => Place::Inside,
            _ => return Err(Wrong),
        };
        if let Block::Formats(list) = block {
            self.formats = list.len();
        }
        Ok(())
    }
}

/// The length of the block that begins so.
fn length_of(head: [u8; BLOCK_HEAD]) -> Result<usize, Wrong> {
    let length = u32::from_le_bytes([head[1], head[2], head[3], head[4]]) as usize;
    if length <= LONGEST_BLOCK {
        Ok(length)
    } else {
        Err(Wrong)
    }
}

/// None for "ready".
fn block_of(kind: u8, content: &[u8], formats: usize) -> Result<Option<Block<'_>>, Wrong> {
    let mut content = Content(content);
    let block = content.block(kind, formats)?;
    if content.0.is_empty() {
        Ok(block)
    } else {
        Err(Wrong)
    }
}

/// The blocks after "ready", each as soon as it has arrived. No more than one block is kept, so an answer may be larger
/// than the memory.
pub struct Reader<R, F> {
    output: R,
    exit_code: F,
    left: u64,
    buffer: Vec<u8>,
    order: Order,
}

/// Reads the output of the reader while it writes. `exit_code` gives its exit code, or None when it was ended, and is asked
/// for once, after the end of the output.
pub fn read<R: Read, F: FnMut() -> Option<u32>>(output: R, exit_code: F) -> Reader<R, F> {
    Reader { output, exit_code, left: MOST_ANSWER, buffer: Vec::new(), order: Order::new() }
}

impl<R: Read, F: FnMut() -> Option<u32>> Reader<R, F> {
    /// None after the last block. Go through all of them: only then is it known that the whole answer is right.
    #[allow(clippy::should_implement_trait)] // A block borrows from this, which an iterator does not allow.
    pub fn next(&mut self) -> Result<Option<Block<'_>>, Wrong> {
        let place = std::mem::replace(&mut self.order.place, Place::Wrong);
        match place {
            Place::Over => {
                self.order.place = Place::Over;
                return Ok(None);
            }
            Place::Wrong => return Err(Wrong),
            Place::Start => {
                let kind = self.fetch()?;
                if block_of(kind, &self.buffer, 0)?.is_some() {
                    return Err(Wrong);
                }
            }
            Place::Inside | Place::Refused => {}
        }
        let kind = self.fetch()?;
        let block = block_of(kind, &self.buffer, self.order.formats)?.ok_or(Wrong)?;
        // Until here every way out leaves it wrong for good.
        let mut order = Order { formats: self.order.formats, place };
        order.check(&block)?;
        if matches!(block, Block::End { .. }) {
            let more = self.output.by_ref().take(1).read_to_end(&mut Vec::new());
            if !matches!(more, Ok(0)) || (self.exit_code)() != Some(0) {
                return Err(Wrong);
            }
        }
        self.order = order;
        Ok(Some(block))
    }

    /// Reads one block and returns what kind it is.
    fn fetch(&mut self) -> Result<u8, Wrong> {
        let mut head = [0; BLOCK_HEAD];
        self.output.read_exact(&mut head).map_err(|_| Wrong)?;
        let length = length_of(head)?;
        self.left = self.left.checked_sub((BLOCK_HEAD + length) as u64).ok_or(Wrong)?;
        self.buffer.clear();
        // Room is made for what arrives, not for what is claimed.
        let read = self.output.by_ref().take(length as u64).read_to_end(&mut self.buffer);
        if read.ok() == Some(length) {
            Ok(head[0])
        } else {
            Err(Wrong)
        }
    }
}

impl<'a> Blocks<'a> {
    fn next_block(&mut self) -> Result<Option<Block<'a>>, Wrong> {
        let (head, content) = self.rest.split_first_chunk::<BLOCK_HEAD>().ok_or(Wrong)?;
        let (content, rest) = content.split_at_checked(length_of(*head)?).ok_or(Wrong)?;
        let block = block_of(head[0], content, self.order.formats)?;
        self.rest = rest;
        Ok(block)
    }
}

/// What is left of one block. Every number is checked against its range before it is used.
struct Content<'a>(&'a [u8]);

impl<'a> Content<'a> {
    fn block(&mut self, kind: u8, formats: usize) -> Result<Option<Block<'a>>, Wrong> {
        Ok(Some(match kind {
            1 => return if self.byte(1)? == 1 { Ok(None) } else { Err(Wrong) },
            2 => {
                let (kind, encoding) = (DocumentKind::from(self.byte(4)?)?, Encoding::from(self.byte(5)?)?);
                let marks = self.byte(7)?;
                Block::Document {
                    kind,
                    encoding,
                    byte_order_mark: marks & 1 != 0,
                    guessed: marks & 2 != 0,
                    from_1904: marks & 4 != 0,
                }
            }
            3 => {
                let (kind, marks) = (SectionKind::from(self.byte(10)?)?, self.byte(2)?);
                Block::Section { kind, hidden: marks != 0, very_hidden: marks == 2, name: self.text()? }
            }
            4 => Block::Paragraph {
                level: self.byte(9)?,
                depth: self.byte(9)?,
                end: LineEnd::from(self.byte(3)?)?,
                runs: self.runs()?,
            },
            5 => Block::TableRow { first: self.byte(1)? == 1, cells: self.list(4, Self::runs)? },
            6 => {
                let (number, hidden) = (self.number(1, 1_048_576)?, self.byte(1)? == 1);
                let mut before = 0;
                let cells = self.list(22, |content| {
                    let cell = content.cell(before, formats)?;
                    before = cell.column;
                    Ok(cell)
                })?;
                Block::SheetRow { number, hidden, cells }
            }
            7 => Block::Formats(self.list(4, Self::text)?),
            8 => {
                Block::Part { read: self.byte(1)? == 1, size: self.size()?, sha256: self.take(32)?, name: self.text()? }
            }
            9 => Block::Note { kind: NoteKind::from(self.byte(5)?)?, text: self.text()? },
            10 => Block::End { complete: self.byte(1)? == 1, reached: self.number(0, 31)? },
            11 => Block::Refused(Refusal::from(self.byte(4)?)?),
            _ => return Err(Wrong),
        }))
    }

    fn cell(&mut self, before: u32, formats: usize) -> Result<Cell<'a>, Wrong> {
        let (column, kind) = (self.number(before + 1, 16_384)?, CellKind::from(self.byte(5)?)?);
        let (marks, format) = (self.byte(3)?, self.number(0, u32::MAX)? as usize);
        if format >= formats.max(1) {
            return Err(Wrong);
        }
        Ok(Cell {
            column,
            kind,
            hidden_column: marks & 1 != 0,
            shared_formula: marks & 2 != 0,
            format,
            value: self.text()?,
            formula: self.text()?,
            shown: self.text()?,
        })
    }

    fn take(&mut self, count: usize) -> Result<&'a [u8], Wrong> {
        let (taken, rest) = self.0.split_at_checked(count).ok_or(Wrong)?;
        self.0 = rest;
        Ok(taken)
    }

    fn array<const N: usize>(&mut self) -> Result<[u8; N], Wrong> {
        self.take(N)?.try_into().map_err(|_| Wrong)
    }

    fn byte(&mut self, most: u8) -> Result<u8, Wrong> {
        let [value] = self.array()?;
        if value <= most {
            Ok(value)
        } else {
            Err(Wrong)
        }
    }

    fn number(&mut self, least: u32, most: u32) -> Result<u32, Wrong> {
        let value = u32::from_le_bytes(self.array()?);
        if (least..=most).contains(&value) {
            Ok(value)
        } else {
            Err(Wrong)
        }
    }

    fn size(&mut self) -> Result<u64, Wrong> {
        let value = u64::from_le_bytes(self.array()?);
        if i64::try_from(value).is_ok() {
            Ok(value)
        } else {
            Err(Wrong)
        }
    }

    fn text(&mut self) -> Result<&'a str, Wrong> {
        let length = self.number(0, u32::MAX)? as usize;
        std::str::from_utf8(self.take(length)?).map_err(|_| Wrong)
    }

    fn runs(&mut self) -> Result<Vec<Run<'a>>, Wrong> {
        self.list(6, |content| {
            let marks = u16::from_le_bytes(content.array()?);
            if marks > 127 {
                return Err(Wrong);
            }
            Ok(Run { marks, text: content.text()? })
        })
    }

    /// Each entry needs some bytes, so no more room is made than was sent.
    fn list<T>(&mut self, least: usize, mut one: impl FnMut(&mut Self) -> Result<T, Wrong>) -> Result<Vec<T>, Wrong> {
        let count = self.number(0, u32::MAX)? as usize;
        if count > self.0.len() / least {
            return Err(Wrong);
        }
        (0..count).map(|_| one(self)).collect()
    }
}
