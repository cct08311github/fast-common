//! Notes what went wrong, so that it can be found later. `../SPEC.md` describes the file.
//!
//! Only numbers and words that are part of the program can reach the file: a stage, an error code, a place in the
//! source. There is no way to hand over a message, a path or anything a person has typed, and none may be added.
//!
//! Nothing here fails: a program works the same when its log cannot be written.
#![deny(missing_docs)]

mod line;
#[cfg(windows)]
mod windows;

use std::fs::{self, File, OpenOptions};
use std::io::{self, Read, Seek, Write};
use std::panic::Location;
use std::path::Path;
use std::sync::{Mutex, Once, OnceLock, PoisonError};
use std::thread;
use std::time::{Duration, Instant, SystemTime};

use line::{Line, Stamp};

/// A larger file is put aside when the program starts.
const PUT_ASIDE: u64 = 128 * 1024;
/// With a file that is still larger once it is open, one that could not be put aside, a run notes no errors.
const TOO_LARGE: u64 = 1024 * 1024;
/// How many errors one run may note. Crashes always are.
const MOST_ERRORS: u32 = 200;
/// How many different errors are counted each on their own. Those after them share one count.
const MOST_COUNTED: usize = 64;

/// How long another program may hold the file alone before the start gives up.
const MOST_WAIT: Duration = Duration::from_millis(100);

/// What is known about an error besides where it happened.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Cause {
    /// Nothing.
    Unknown,
    /// The number Windows gave.
    Code(i32),
    /// A name that is part of the program, never one that was read or typed.
    Name(&'static str),
}

impl From<()> for Cause {
    fn from((): ()) -> Self {
        Cause::Unknown
    }
}

impl From<i32> for Cause {
    fn from(code: i32) -> Self {
        Cause::Code(code)
    }
}

impl From<&'static str> for Cause {
    fn from(name: &'static str) -> Self {
        Cause::Name(name)
    }
}

/// Its number, or else its kind. Never its message, which may hold a path.
impl From<&io::Error> for Cause {
    fn from(error: &io::Error) -> Self {
        match error.raw_os_error() {
            Some(code) => Cause::Code(code),
            None => error.kind().into(),
        }
    }
}

impl From<io::ErrorKind> for Cause {
    fn from(kind: io::ErrorKind) -> Self {
        use io::ErrorKind::*;
        Cause::Name(match kind {
            NotFound => "NotFound",
            PermissionDenied => "PermissionDenied",
            AlreadyExists => "AlreadyExists",
            WouldBlock => "WouldBlock",
            InvalidInput => "InvalidInput",
            InvalidData => "InvalidData",
            TimedOut => "TimedOut",
            WriteZero => "WriteZero",
            StorageFull => "StorageFull",
            FileTooLarge => "FileTooLarge",
            Interrupted => "Interrupted",
            Unsupported => "Unsupported",
            UnexpectedEof => "UnexpectedEof",
            OutOfMemory => "OutOfMemory",
            _ => "Other",
        })
    }
}

type Seen = (&'static str, &'static str, u32, Cause, u32);

#[derive(Default)]
struct Counts {
    seen: Vec<Seen>,
    /// How often an error came that found no room among those counted on their own.
    others: u32,
    noted: u32,
}

struct Log {
    /// Open for as long as the program runs, so that a crash has nothing to look for. Each line is one append.
    file: File,
    /// Holds the time of the start until the program ends as it should.
    running: Option<File>,
    version: &'static str,
    #[cfg(windows)]
    image: windows::Image,
    counts: Mutex<Counts>,
}

static LOG: OnceLock<Log> = OnceLock::new();

/// Starts the log of a program below its own folder, such as `%LOCALAPPDATA%\FastNotes`. Until then, and if this
/// fails, everything else here does nothing. A program raised through UAC gets no log: the folder belongs to someone
/// with fewer rights. Accounts whose rights are not split cannot be told apart (`../SPEC.md`).
///
/// Only the first start that succeeds counts; later ones give false and touch nothing.
pub fn start(folder: &Path, version: &'static str) -> bool {
    // One at a time: a log that is opened and then not used would leave its mark, and the next run would take that for
    // an interrupted one.
    static STARTING: Mutex<()> = Mutex::new(());
    let _turn = STARTING.lock().unwrap_or_else(PoisonError::into_inner);
    if LOG.get().is_some() {
        return false;
    }
    match Log::open(folder, version) {
        Ok(log) => LOG.set(log).is_ok(),
        Err(_) => false,
    }
}

/// Notes crashes of all threads: panics and, on Windows, errors outside Rust. What happened before still happens
/// afterwards. A program that ends itself in its own way calls [`panicked`] and [`faulted`] instead. It must also see
/// to it that it ends when something goes wrong once more while it does so.
///
/// The program has to be built with `panic = "abort"`, as every panic is taken for its end: one that is caught would
/// still clear the mark of the run, and is not among the errors whose number is limited.
///
/// Calls after the first do nothing.
pub fn catch_crashes() {
    static CATCHING: Once = Once::new();
    CATCHING.call_once(|| {
        let before = std::panic::take_hook();
        std::panic::set_hook(Box::new(move |about| {
            panicked(about.location());
            before(about);
        }));
        #[cfg(windows)]
        windows::catch_faults();
    });
}

/// Notes a panic. Its message is left out, as it may quote what was being worked on. As with [`catch_crashes`], the
/// program has to be built with `panic = "abort"`.
pub fn panicked(at: Option<&Location<'_>>) {
    if let Some(log) = LOG.get() {
        log.crash(|line| {
            line.word("stage", "Panic");
            if let Some(at) = at {
                line.place(at.file(), at.line());
            }
            #[cfg(windows)]
            line.frames(log.image.calls());
        });
    }
}

/// Notes an error that is not Rust's, by its code and the address where it happened. Uses no memory from the heap,
/// waits for no lock and does not look at the stack, as any of them may be what is broken.
#[cfg(windows)]
pub fn faulted(code: i32, address: usize) {
    if let Some(log) = LOG.get() {
        log.crash(|line| {
            line.word("stage", "Fault");
            line.code(code);
            line.frames(log.image.offset(address));
        });
    }
}

/// Notes the calls that led to an error. A line of its own, after the other: the stack may be damaged, and looking at
/// it may end the program or wait for a lock of Windows.
#[cfg(windows)]
fn fault_calls() {
    if let Some(log) = LOG.get() {
        log.crash(|line| {
            line.word("stage", "FaultCalls");
            line.frames(log.image.calls());
        });
    }
}

/// Notes that something did not work, in a stage named in the program, such as `Save`. The same error in the same place
/// is noted the 1st, 10th, 100th time and so on; after very many different ones, the new ones are counted together
/// (`../SPEC.md`).
#[track_caller]
pub fn error(stage: &'static str, cause: impl Into<Cause>) {
    let at = Location::caller();
    if let Some(log) = LOG.get() {
        log.error(stage, cause.into(), at.file(), at.line());
    }
}

/// The program ends as it should. Without this the next start notes that it was interrupted.
pub fn end() {
    if let Some(log) = LOG.get() {
        log.end();
    }
}

impl Log {
    fn open(folder: &Path, version: &'static str) -> io::Result<Self> {
        Self::open_unless_raised(folder, version, is_raised)
    }

    /// The question is a parameter only so that tests can answer it.
    fn open_unless_raised(
        folder: &Path,
        version: &'static str,
        is_raised: impl FnOnce() -> io::Result<bool>,
    ) -> io::Result<Self> {
        if !folder.is_absolute() {
            return Err(io::ErrorKind::InvalidInput.into());
        }
        #[cfg(windows)]
        windows::check(folder)?;
        if is_raised()? {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        fs::create_dir_all(folder)?;
        real_folder(folder)?;
        let folder = &folder.join("Logs");
        match fs::create_dir(folder) {
            Err(error) if error.kind() != io::ErrorKind::AlreadyExists => return Err(error),
            _ => real_folder(folder)?,
        }

        let path = folder.join("errors.log");
        let running = open_real(OpenOptions::new().read(true).write(true).create(true), &folder.join("running")).ok();
        // Whoever holds the mark looks after the files. Two that start at once could otherwise both put the file aside,
        // the second one over what the first one had just kept; without a mark that opens they cannot be told apart.
        // The lock lasts as long as the file is open.
        let running = running.filter(|mark| mark.try_lock().is_ok());
        let is_large = || fs::symlink_metadata(&path).is_ok_and(|about| about.len() > PUT_ASIDE);
        if running.is_some() && is_large() && is_unused(&path) {
            // If it fails, the next start tries again.
            let _ = fs::rename(&path, folder.join("errors.previous.log"));
        }
        let mut open = OpenOptions::new();
        open.append(true).create(true);
        let file = once_shared(|| open_real(&mut open, &path))?;
        // As if the run had noted all that it may: the first error gets the line that says so. A file whose size cannot
        // be read counts as too large.
        let noted = if file.metadata().is_ok_and(|about| about.len() <= TOO_LARGE) { 0 } else { MOST_ERRORS };
        // The last run may have stopped in the middle of a line. If it cannot be told, an empty line does no harm.
        if file.metadata().map_or(true, |about| about.len() > 0) && !matches!(last_byte(&path), Ok(b'\n')) {
            let _ = (&file).write_all(b"\n");
        }
        let log = Log {
            file,
            running,
            version,
            #[cfg(windows)]
            image: windows::Image::of_program(),
            // Room for all of it now: `error` is also called when no memory is left.
            counts: Mutex::new(Counts { seen: Vec::with_capacity(MOST_COUNTED), others: 0, noted }),
        };
        // Some platforms allocate the mutex on its first lock. Do that before errors can be reported.
        drop(log.counts.lock().unwrap_or_else(PoisonError::into_inner));
        Ok(log.begin())
    }

    /// Looks at how the last run ended. Without the mark, which another one that still goes on may hold, there is
    /// nothing to look at.
    fn begin(mut self) -> Self {
        let Some(mut running) = self.running.take() else { return self };
        let mut before = Vec::new();
        let is_read = (&running).take(64).read_to_end(&mut before).is_ok();
        if is_read && !before.is_empty() {
            self.write("interrupted", |line| {
                line.word("previousStart", Stamp::text_of(&before).unwrap_or("unknown"));
            });
        }
        let is_marked = running.set_len(0).is_ok()
            && running.rewind().is_ok()
            && running.write_all(Stamp::of(SystemTime::now()).as_str().as_bytes()).is_ok();
        if is_marked {
            self.running = Some(running);
        }
        self
    }

    fn end(&self) {
        if let Some(running) = &self.running {
            let _ = running.set_len(0);
        }
    }

    fn crash(&self, tell: impl FnOnce(&mut Line)) {
        if self.write("crash", tell) {
            // It has been told; the next start need not say it again.
            self.end();
        }
    }

    fn error(&self, stage: &'static str, cause: Cause, file: &'static str, at: u32) {
        let count = {
            let Ok(mut counts) = self.counts.lock() else { return };
            let Counts { seen, others, noted } = &mut *counts;
            let is_room = seen.len() < MOST_COUNTED;
            let known = seen.iter_mut().find(|s| (s.0, s.1, s.2, s.3) == (stage, file, at, cause));
            // The count of its own, or none for one of those that share theirs.
            let own = match known {
                Some(known) => {
                    known.4 = known.4.saturating_add(1);
                    Some(known.4)
                }
                None if is_room => {
                    seen.push((stage, file, at, cause, 1));
                    Some(1)
                }
                None => None,
            };
            let count = own.unwrap_or_else(|| {
                *others = others.saturating_add(1);
                *others
            });
            if !is_power_of_ten(count) || *noted > MOST_ERRORS {
                return;
            }
            *noted += 1;
            if *noted > MOST_ERRORS {
                drop(counts);
                self.write("full", |_| {});
                return;
            }
            // A shared count says nothing about this error, so it is not written.
            own.unwrap_or(1)
        };
        self.write("error", |line| {
            line.word("stage", stage);
            line.place(file, at);
            match cause {
                Cause::Unknown => {}
                Cause::Code(code) => line.code(code),
                Cause::Name(name) => line.word("cause", name),
            }
            if count > 1 {
                line.number("count", count);
            }
        });
    }

    /// One line in one write, so that lines of several threads or programs do not mix. Not even a crash waits for the
    /// disk: Windows keeps what was written when the program ends, and a busy disk could hold up its end.
    fn write(&self, kind: &'static str, tell: impl FnOnce(&mut Line)) -> bool {
        let mut line = Line::new(Stamp::of(SystemTime::now()));
        line.word("version", self.version);
        line.word("kind", kind);
        tell(&mut line);
        (&self.file).write_all(line.end()).is_ok()
    }
}

fn last_byte(path: &Path) -> io::Result<u8> {
    let mut file = open_real(OpenOptions::new().read(true), path)?;
    file.seek(io::SeekFrom::End(-1))?;
    let mut byte = [0];
    file.read_exact(&mut byte)?;
    Ok(byte[0])
}

/// Tries again while another program holds the file alone, as one that looks whether it is unused does for a moment.
fn once_shared<T>(mut open: impl FnMut() -> io::Result<T>) -> io::Result<T> {
    const SHARING_VIOLATION: i32 = 32;
    let start = Instant::now();
    loop {
        match open() {
            Err(error) if error.raw_os_error() == Some(SHARING_VIOLATION) && start.elapsed() < MOST_WAIT => {
                thread::sleep(Duration::from_millis(5));
            }
            done => return done,
        }
    }
}

#[cfg(windows)]
use windows::is_raised;

/// Only for tests: no tool runs elsewhere.
#[cfg(not(windows))]
fn is_raised() -> io::Result<bool> {
    Ok(false)
}

fn is_power_of_ten(mut count: u32) -> bool {
    while count >= 10 && count.is_multiple_of(10) {
        count /= 10;
    }
    count == 1
}

/// Refuses a link, which could lead the log to some other place.
fn real_folder(path: &Path) -> io::Result<()> {
    let about = fs::symlink_metadata(path)?;
    if about.is_dir() && !is_link(&about) {
        Ok(())
    } else {
        Err(io::ErrorKind::InvalidInput.into())
    }
}

#[cfg(windows)]
fn is_link(about: &fs::Metadata) -> bool {
    use std::os::windows::fs::MetadataExt;
    about.file_attributes() & windows_sys::Win32::Storage::FileSystem::FILE_ATTRIBUTE_REPARSE_POINT != 0
}

#[cfg(not(windows))]
fn is_link(about: &fs::Metadata) -> bool {
    about.is_symlink()
}

/// Whether no program has the file open. One that has would go on writing to it under its new name.
#[cfg(windows)]
fn is_unused(path: &Path) -> bool {
    use std::os::windows::fs::OpenOptionsExt;
    use windows_sys::Win32::Storage::FileSystem::{DELETE, FILE_FLAG_OPEN_REPARSE_POINT};
    OpenOptions::new().access_mode(DELETE).share_mode(0).custom_flags(FILE_FLAG_OPEN_REPARSE_POINT).open(path).is_ok()
}

/// Only for tests: no tool runs elsewhere.
#[cfg(not(windows))]
fn is_unused(_: &Path) -> bool {
    true
}

/// Opens the file itself, never what a link points to.
#[cfg(windows)]
fn open_real(options: &mut OpenOptions, path: &Path) -> io::Result<File> {
    use std::os::windows::fs::OpenOptionsExt;
    let file =
        options.custom_flags(windows_sys::Win32::Storage::FileSystem::FILE_FLAG_OPEN_REPARSE_POINT).open(path)?;
    let about = file.metadata()?;
    if about.is_file() && !is_link(&about) {
        Ok(file)
    } else {
        Err(io::ErrorKind::InvalidInput.into())
    }
}

#[cfg(not(windows))]
fn open_real(options: &mut OpenOptions, path: &Path) -> io::Result<File> {
    if fs::symlink_metadata(path).is_ok_and(|about| !about.is_file()) {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    options.open(path)
}

#[cfg(test)]
mod tests;
