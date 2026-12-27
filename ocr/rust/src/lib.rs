//! What a program sends to FastOcr, and what comes back (`ocr/SPEC.md`).
#![forbid(unsafe_code)]
use std::fmt;

/// The most that may follow after the length in front of an answer.
pub const LONGEST_ANSWER: usize = 32 << 20;
const MOST_SIDE: u32 = 10_000;
const MOST_PIXELS: u32 = 25_000_000;
const MOST_LINES: usize = 3000;
const MOST_CHARACTERS: usize = 10_000;
const VERSION: u8 = 1;

/// The answer does not follow the format, and nothing of it may be used.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Wrong;

impl fmt::Display for Wrong {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("the answer of the reader does not follow its format")
    }
}

impl std::error::Error for Wrong {}

/// A line of text that was read from a picture. `x` and `y` are the corner where the line starts, on the side of the
/// tops of its characters. All of it comes from the picture and is as untrusted as that.
#[derive(Clone, Debug, PartialEq)]
pub struct Line<'a> {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
    /// Clockwise, in radians.
    pub angle: f64,
    /// From 0 to 1.
    pub sure: f64,
    pub characters: Vec<Character<'a>>,
}

impl Line<'_> {
    pub fn text(&self) -> String {
        self.characters.iter().map(|c| c.text).collect()
    }
}

/// `start` and `end` are measured along the line.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Character<'a> {
    pub text: &'a str,
    pub start: f64,
    pub end: f64,
}

/// What comes before the pixels of a picture. None when it is too large.
pub fn head(width: u32, height: u32) -> Option<[u8; 8]> {
    let side = 1..=MOST_SIDE;
    if !side.contains(&width) || !side.contains(&height) || width * height > MOST_PIXELS {
        return None;
    }
    let mut head = [0; 8];
    head[..4].copy_from_slice(&width.to_le_bytes());
    head[4..].copy_from_slice(&height.to_le_bytes());
    Some(head)
}

/// The lines in reading order. `answer` is what follows the length, and the size is that of the picture; the answer
/// before the first picture is read as for a size of 1.
pub fn lines(answer: &[u8], width: u32, height: u32) -> Result<Vec<Line<'_>>, Wrong> {
    let mut content = Content(answer);
    if content.array()? != [VERSION] {
        return Err(Wrong);
    }
    // A tilted line can begin outside of the picture and be longer than its sides.
    let far = 2.0 * (f64::from(width) + f64::from(height));
    let lines = content.list(MOST_LINES, 6 * 8 + 4, |content| {
        Ok(Line {
            x: content.real(-far, far)?,
            y: content.real(-far, far)?,
            width: content.real(0.0, far)?,
            height: content.real(0.0, far)?,
            angle: content.real(-7.0, 7.0)?,
            sure: content.real(0.0, 1.0)?,
            characters: content.list(MOST_CHARACTERS, 1 + 1 + 2 * 8, |content| {
                let (text, start) = (content.text()?, content.real(0.0, far)?);
                Ok(Character { text, start, end: content.real(start, far)? })
            })?,
        })
    })?;
    if content.0.is_empty() {
        Ok(lines)
    } else {
        Err(Wrong)
    }
}

struct Content<'a>(&'a [u8]);

impl<'a> Content<'a> {
    fn take(&mut self, count: usize) -> Result<&'a [u8], Wrong> {
        let (taken, rest) = self.0.split_at_checked(count).ok_or(Wrong)?;
        self.0 = rest;
        Ok(taken)
    }

    fn array<const N: usize>(&mut self) -> Result<[u8; N], Wrong> {
        self.take(N)?.try_into().map_err(|_| Wrong)
    }

    /// What is not a number is in no range.
    fn real(&mut self, least: f64, most: f64) -> Result<f64, Wrong> {
        let value = f64::from_le_bytes(self.array()?);
        if (least..=most).contains(&value) {
            Ok(value)
        } else {
            Err(Wrong)
        }
    }

    fn text(&mut self) -> Result<&'a str, Wrong> {
        let [length] = self.array()?;
        match std::str::from_utf8(self.take(length.into())?) {
            Ok(text) if !text.is_empty() => Ok(text),
            _ => Err(Wrong),
        }
    }

    /// Each entry needs some bytes, so no more room is made than was sent.
    fn list<T>(
        &mut self,
        most: usize,
        least: usize,
        mut one: impl FnMut(&mut Self) -> Result<T, Wrong>,
    ) -> Result<Vec<T>, Wrong> {
        let count = u32::from_le_bytes(self.array()?) as usize;
        if count > most || count > self.0.len() / least {
            return Err(Wrong);
        }
        (0..count).map(|_| one(self)).collect()
    }
}
