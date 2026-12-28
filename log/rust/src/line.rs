//! One line of the log, made without the heap.
use std::fmt::{self, Write};
use std::time::{SystemTime, UNIX_EPOCH};

/// A time as `2026-01-02T03:04:05.678Z`.
pub struct Stamp([u8; Stamp::LEN]);

impl Stamp {
    const LEN: usize = 24;

    pub fn of(time: SystemTime) -> Self {
        let since = time.duration_since(UNIX_EPOCH).unwrap_or_default();
        let seconds = since.as_secs();
        let (year, month, day) = date((seconds / 86_400) as i64);
        let mut text = Text::<{ Stamp::LEN }>::default();
        let _ = write!(
            text,
            "{year:04}-{month:02}-{day:02}T{:02}:{:02}:{:02}.{:03}Z",
            seconds / 3600 % 24,
            seconds / 60 % 60,
            seconds % 60,
            since.subsec_millis()
        );
        Stamp(text.bytes)
    }

    pub fn as_str(&self) -> &str {
        std::str::from_utf8(&self.0).unwrap_or("unknown")
    }

    /// The text of a time that was written before, if it is one. Someone else may have changed the file.
    pub fn text_of(bytes: &[u8]) -> Option<&str> {
        let is_time = bytes.len() == Self::LEN
            && bytes.iter().zip(b"0000-00-00T00:00:00.000Z").all(|(byte, like)| match like {
                b'0' => byte.is_ascii_digit(),
                _ => byte == like,
            });
        std::str::from_utf8(bytes).ok().filter(|_| is_time)
    }
}

/// Year, month and day from the days since 1970, after Howard Hinnant's `civil_from_days`.
fn date(days: i64) -> (i64, i64, i64) {
    let days = days + 719_468;
    let era = days.div_euclid(146_097);
    let of_era = days.rem_euclid(146_097);
    let year = (of_era - of_era / 1460 + of_era / 36_524 - of_era / 146_096) / 365;
    let of_year = of_era - (365 * year + year / 4 - year / 100);
    let shifted = (5 * of_year + 2) / 153;
    let day = of_year - (153 * shifted + 2) / 5 + 1;
    let month = if shifted < 10 { shifted + 3 } else { shifted - 9 };
    (year + era * 400 + i64::from(month <= 2), month, day)
}

/// Text of limited length. What does not fit is left out.
struct Text<const N: usize> {
    bytes: [u8; N],
    len: usize,
}

impl<const N: usize> Default for Text<N> {
    fn default() -> Self {
        Text { bytes: [0; N], len: 0 }
    }
}

impl<const N: usize> Write for Text<N> {
    fn write_str(&mut self, text: &str) -> fmt::Result {
        for byte in text.bytes() {
            *self.bytes.get_mut(self.len).ok_or(fmt::Error)? = byte;
            self.len += 1;
        }
        Ok(())
    }
}

/// How many calls a line names.
pub const MOST_CALLS: usize = 16;

pub struct Line(Text<{ Line::MOST }>);

impl Line {
    /// Room for everything a line can hold, except for names much longer than ours.
    pub const MOST: usize = 512;

    pub fn new(time: Stamp) -> Self {
        let mut line = Line(Text::default());
        line.add(time.as_str());
        line
    }

    fn add(&mut self, text: &str) {
        // One byte stays free for the end of the line.
        for byte in text.bytes().take(Self::MOST - 1 - self.0.len) {
            self.0.bytes[self.0.len] = byte;
            self.0.len += 1;
        }
    }

    /// Our own words are plain. Should one not be, it still cannot break the line.
    fn add_plain(&mut self, text: &str) {
        for part in text.chars() {
            let is_plain = part.is_ascii_alphanumeric() || matches!(part, '.' | '_' | '-' | '/' | ':');
            let mut room = [0; 4];
            self.add(if is_plain { part.encode_utf8(&mut room) } else { "?" });
        }
    }

    fn add_number(&mut self, number: fmt::Arguments<'_>) {
        let mut text = Text::<16>::default();
        let _ = text.write_fmt(number);
        self.add(std::str::from_utf8(&text.bytes[..text.len]).unwrap_or("?"));
    }

    fn name(&mut self, name: &'static str) {
        self.add(" ");
        self.add(name);
        self.add("=");
    }

    pub fn word(&mut self, name: &'static str, word: &str) {
        self.name(name);
        self.add_plain(word);
    }

    pub fn number(&mut self, name: &'static str, number: u32) {
        self.name(name);
        self.add_number(format_args!("{number}"));
    }

    pub fn code(&mut self, code: i32) {
        self.name("code");
        self.add_number(format_args!("0x{code:08X}"));
    }

    pub fn place(&mut self, file: &str, line: u32) {
        self.name("at");
        let (part, rest) = short(file);
        self.add_plain(part);
        // A path of Windows and of Linux read the same.
        for piece in rest.split(['/', '\\']).filter(|piece| !piece.is_empty()) {
            self.add("/");
            self.add_plain(piece);
        }
        self.add(":");
        self.add_number(format_args!("{line}"));
    }

    /// Offsets into the program file, the innermost call first.
    #[cfg_attr(not(windows), allow(dead_code))]
    pub fn frames(&mut self, offsets: impl IntoIterator<Item = u32>) {
        for (nth, offset) in offsets.into_iter().take(MOST_CALLS).enumerate() {
            if nth == 0 {
                self.name("frames");
            } else {
                self.add(",");
            }
            self.add_number(format_args!("{offset:X}"));
        }
    }

    pub fn end(&mut self) -> &[u8] {
        self.0.bytes[self.0.len] = b'\n';
        &self.0.bytes[..=self.0.len]
    }
}

/// The name of the part and the path within its `src`, or else only the name of the file. A path into a package of
/// others begins with folders of the computer that built the program, which nobody needs to know. Nor may the folder of
/// a person be taken for a part. A full path that Cargo or the compiler did not make may have its last `src` far above
/// the file, so there only a file directly in it keeps its part.
fn short(path: &str) -> (&str, &str) {
    let is_slash = |c: char| c == '/' || c == '\\';
    let whole = path.trim_end_matches(is_slash);
    let is_absolute = whole.starts_with(is_slash) || whole.as_bytes().get(1) == Some(&b':');
    for (at, _) in whole.rmatch_indices("src") {
        let (before, after) = (&whole[..at], &whole[at + 3..]);
        if after.starts_with(is_slash) && before.ends_with(is_slash) {
            let before = before.trim_end_matches(is_slash);
            // Two separators in a row name no folder between them.
            let mut folders = before.rsplit(is_slash).filter(|folder| !folder.is_empty());
            let part = folders.next().unwrap_or_default();
            let above = folders.next().unwrap_or_default();
            let is_deeper = || after.split(is_slash).filter(|piece| !piece.is_empty()).nth(1).is_some();
            if is_absolute
                && (["home", "users"].iter().any(|all| above.eq_ignore_ascii_case(all))
                    || is_deeper() && !is_of_cargo(before))
            {
                break;
            }
            // A drive or nothing at all is no name.
            if !part.is_empty() && !part.contains(':') {
                return (part, after);
            }
        }
    }
    (whole.rsplit(is_slash).next().unwrap_or_default(), "")
}

/// Whether these folders of a full path are ones of a package that Cargo keeps for others, or ones that the compiler names
/// its own library by. Below them, the last `src` of a path is that of a package. Cargo has at least two folders between
/// its own and that `src`.
fn is_of_cargo(folders: &str) -> bool {
    let mut names = folders.split(['/', '\\']).filter(|name| !name.is_empty());
    if folders.starts_with('/') && names.clone().next() == Some("rustc") {
        return true;
    }
    let mut above = "";
    names.any(|name| matches!((std::mem::replace(&mut above, name), name), ("registry", "src") | ("git", "checkouts")))
        && names.nth(1).is_some()
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    fn stamp(seconds: u64) -> String {
        Stamp::of(UNIX_EPOCH + Duration::from_millis(seconds * 1000 + 7)).as_str().to_owned()
    }

    #[test]
    fn times_are_right() {
        assert_eq!(stamp(0), "1970-01-01T00:00:00.007Z");
        assert_eq!(stamp(951_782_399), "2000-02-28T23:59:59.007Z");
        assert_eq!(stamp(951_782_400), "2000-02-29T00:00:00.007Z");
        assert_eq!(stamp(951_868_800), "2000-03-01T00:00:00.007Z");
        assert_eq!(stamp(1_798_761_599), "2026-12-31T23:59:59.007Z");
        assert_eq!(stamp(1_798_761_600), "2027-01-01T00:00:00.007Z");
        assert_eq!(stamp(4_107_542_400), "2100-03-01T00:00:00.007Z");
    }

    #[test]
    fn only_a_time_is_read_back() {
        assert_eq!(Stamp::text_of(b"2026-01-02T03:04:05.678Z"), Some("2026-01-02T03:04:05.678Z"));
        for wrong in
            [&b""[..], b"2026-01-02T03:04:05.678", b"2026-01-02T03:04:05.678Z ", b"C:\\secret\\report-2026.txt"]
        {
            assert_eq!(Stamp::text_of(wrong), None);
        }
    }

    fn place(path: &str) -> String {
        let mut line = Line(Text::default());
        line.place(path, 12);
        String::from_utf8(line.end().to_vec()).unwrap()
    }

    #[test]
    fn a_place_does_not_tell_who_built_the_program() {
        assert_eq!(place(r"crates\app\src\win\frame.rs"), " at=app/win/frame.rs:12\n");
        assert_eq!(place("crates/app/src/main.rs"), " at=app/main.rs:12\n");
        assert_eq!(
            place(r"C:\Users\someone\.cargo\git\checkouts\fast-common-1f\e4\ui\src\draw.rs"),
            " at=ui/draw.rs:12\n"
        );
        assert_eq!(
            place("/home/someone/.cargo/registry/src/index-1/aes-0.9.4/src/lib.rs"),
            " at=aes-0.9.4/lib.rs:12\n"
        );
        assert_eq!(place("/rustc/3acc79c0c/library/core/src/option.rs"), " at=core/option.rs:12\n");
        assert_eq!(place(r"C:\Users\someone\build\made.rs"), " at=made.rs:12\n");
        assert_eq!(place(r"C:\src\made.rs"), " at=made.rs:12\n");
        // What lies directly below the folder of all people is the name of one.
        assert_eq!(place("/home/someone/src/main.rs"), " at=main.rs:12\n");
        assert_eq!(place("/var/Home/someone/src/a/frame.rs"), " at=frame.rs:12\n");
        assert_eq!(place(r"C:\Users\someone\src\win\frame.rs"), " at=frame.rs:12\n");
        assert_eq!(place(r"d:\USERS\someone\src\frame.rs"), " at=frame.rs:12\n");
        assert_eq!(place("/home/someone/app/src/main.rs"), " at=app/main.rs:12\n");
        // The file is not in the `src` of its package, and one further up holds the folders of a person.
        assert_eq!(place("/work/src/someone/tool/made.rs"), " at=made.rs:12\n");
        assert_eq!(place(r"D:\x\src\someone\tool\lib\made.rs"), " at=made.rs:12\n");
        assert_eq!(place("/x/src/someone/registry/made.rs"), " at=made.rs:12\n");
        // Folders named as those of Cargo, without the two that it has below them.
        assert_eq!(place(r"D:\git\checkouts\src\someone\tool\made.rs"), " at=made.rs:12\n");
        assert_eq!(place("/d/git/checkouts/src/someone/tool/made.rs"), " at=made.rs:12\n");
        assert_eq!(place("/d/registry/src/one/src/someone/tool/made.rs"), " at=made.rs:12\n");
        // Modules of a package of others keep their place.
        assert_eq!(place(r"D:\c\registry\src\index-1\aes-0.9.4\src\a\b.rs"), " at=aes-0.9.4/a/b.rs:12\n");
        assert_eq!(place("/c/git/checkouts/common-1f/e4/ui/src/a/b.rs"), " at=ui/a/b.rs:12\n");
        assert_eq!(place("/rustc/3acc79c0c/library/std/src/sys/b.rs"), " at=std/sys/b.rs:12\n");
        assert_eq!(place("/home//someone/src/main.rs"), " at=main.rs:12\n");
        assert_eq!(place(r"C:\Users\\someone\src\frame.rs"), " at=frame.rs:12\n");
        assert_eq!(place("src/main.rs"), " at=main.rs:12\n");
        assert_eq!(place("a\nb c.rs"), " at=a?b?c.rs:12\n");
    }

    #[test]
    fn a_line_stays_one_line_of_limited_length() {
        let mut line = Line::new(Stamp::of(UNIX_EPOCH));
        line.word("stage", "a b\r\nc=密碼");
        line.code(-2_147_024_891);
        line.frames(0..40);
        let text = String::from_utf8(line.end().to_vec()).unwrap();
        assert_eq!(
            text,
            "1970-01-01T00:00:00.000Z stage=a?b??c??? code=0x80070005 frames=0,1,2,3,4,5,6,7,8,9,A,B,C,D,E,F\n"
        );
        for _ in 0..200 {
            line.word("stage", "Save");
        }
        let long = line.end();
        assert_eq!(long.len(), Line::MOST);
        assert_eq!(long.iter().filter(|byte| **byte == b'\n').count(), 1);
    }

    #[test]
    fn the_longest_crash_fits() {
        let mut line = Line::new(Stamp::of(UNIX_EPOCH));
        line.word("version", "100.100.100");
        line.word("kind", "crash");
        line.word("stage", "FaultCalls");
        line.place("crates/setup-core/src/a/rather/long/way/to/some/file/of_ours.rs", u32::MAX);
        line.code(-1);
        line.frames([u32::MAX; MOST_CALLS]);
        assert!(line.end().ends_with(b",FFFFFFFF\n"));
    }
}
