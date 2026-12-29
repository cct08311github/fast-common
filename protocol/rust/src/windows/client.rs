//! The asking end: through the pipe, or by starting the program.
use std::io::{self, Read, Write};
use std::os::windows::io::{AsRawHandle, OwnedHandle};
use std::path::Path;
use std::process::{Command, Stdio};
use std::sync::mpsc;
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::{
    ERROR_FILE_NOT_FOUND, ERROR_PIPE_BUSY, ERROR_SEM_TIMEOUT, GENERIC_READ, GENERIC_WRITE,
};
use windows_sys::Win32::Storage::FileSystem::{
    CreateFileW, FileIdInfo, GetFileInformationByHandleEx, GetFinalPathNameByHandleW, FILE_FLAG_OVERLAPPED,
    FILE_ID_INFO, FILE_NAME_NORMALIZED, OPEN_EXISTING, SECURITY_IDENTIFICATION, SECURITY_SQOS_PRESENT, VOLUME_NAME_DOS,
};
use windows_sys::Win32::System::Pipes::{GetNamedPipeServerProcessId, WaitNamedPipeW};
use windows_sys::Win32::System::Threading::{
    OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION,
};
use windows_sys::Win32::UI::WindowsAndMessaging::AllowSetForegroundWindow;

use super::channel::{Channel, Until};
use super::identity::{owner_of, Identity};
use super::{ok, owned, raw, wide, EXCHANGE};
use crate::path::{is_same_file, Seen};
use crate::{frame, text, Answer, Code, Program, Request, MOST};

/// Why there is no answer. Only after `NotRunning` may the same request be sent in the other way.
#[derive(Debug)]
pub enum Failed {
    /// The program has no pipe. Nothing was sent.
    NotRunning,
    /// The pipe is not one to send to, or this program may not ask. Nothing was sent.
    NotAllowed(String),
    /// The receiver would refuse this request. Nothing was sent.
    Invalid(Code),
    /// Nothing was sent, for another reason, such as a program file that cannot be started.
    NotSent(io::Error),
    /// The request was sent, but no proper answer came, neither from the program nor, when a started one passed the
    /// request on, from the open one. It must not be sent again.
    NoAnswer,
}

const START: Duration = Duration::from_secs(15);

/// Asks a program that is open. `file` is the program file that is meant.
pub fn ask(program: Program, file: &Path, request: &Request) -> Result<Answer, Failed> {
    let text = request.to_text().map_err(Failed::Invalid)?;
    pass_on(program, file, &text, &request.id, limit(request), EXCHANGE)
}

/// Starts a program that is not open and gives it the request.
///
/// The started program inherits every handle of this one that is marked inheritable, as the standard library has no
/// stable way to name only some. So the caller must leave none open: the other program would hold on to it.
pub fn start_with(file: &Path, request: &Request) -> Result<Answer, Failed> {
    let text = request.to_text().map_err(Failed::Invalid)?;
    if me()?.raised {
        return Err(raised());
    }
    // From here on it may have arrived.
    let answer = output(file, "--request", Some(text), START).map_err(Failed::NotSent)?;
    answer.and_then(|text| Answer::read_from_started(&text, &request.id)).ok_or(Failed::NoAnswer)
}

/// Which actions a program offers, for a version that is known to support the question. None when it does not say,
/// and without starting it when this program is raised or cannot tell who it runs as.
///
/// The started program inherits handles as with [`start_with`].
pub fn capabilities_of(program: Program, file: &Path) -> Option<Vec<String>> {
    capabilities_as(&me().ok()?, program, file)
}

pub(super) fn capabilities_as(me: &Identity, program: Program, file: &Path) -> Option<Vec<String>> {
    if me.raised {
        return None;
    }
    let fields = text::read(&output(file, "--capabilities", None, START).ok()??)?;
    if fields.get("version")?.as_u64()? != 1 || fields.get("program")?.as_str()? != program.name() {
        return None;
    }
    let actions = fields.get("actions")?.as_array()?;
    actions.iter().map(|action| action.as_str().map(str::to_owned)).collect()
}

/// For the exchange through the pipe, which is shorter for what is asked while someone waits.
pub(super) fn limit(request: &Request) -> Duration {
    match request.action {
        crate::Action::Status(_) | crate::Action::Search(_) => Duration::from_secs(1),
        _ => EXCHANGE,
    }
}

fn me() -> Result<Identity, Failed> {
    Identity::of_this_program().map_err(Failed::NotSent)
}

fn raised() -> Failed {
    Failed::NotAllowed("this program runs with raised rights".into())
}

/// Sends a text that is known to be a proper request. `patience` is for reaching a pipe that is busy.
pub(super) fn pass_on(
    program: Program,
    file: &Path,
    text: &[u8],
    id: &str,
    limit: Duration,
    patience: Duration,
) -> Result<Answer, Failed> {
    let me = me()?;
    if me.raised {
        return Err(raised());
    }
    let start = Instant::now();
    let channel = open(&me.pipe(program), start + limit.min(patience))?;
    check(&channel, &me, file)?;
    let until = Until { deadline: Some(start + limit), stop: None };
    // Nothing has gone out yet, so a time that is up by now is not an answer that stayed out.
    until.check().map_err(Failed::NotSent)?;
    // From here on it may have arrived.
    channel.send(text, until).map_err(|_| Failed::NoAnswer)?;
    let answer = channel.receive(MOST, until).ok().flatten().ok_or(Failed::NoAnswer)?;
    Answer::read(&answer, id).ok_or(Failed::NoAnswer)
}

fn open(name: &str, deadline: Instant) -> Result<Channel, Failed> {
    let name = wide(name);
    // The other end may find out who asks, but not act in that name.
    let flags = FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION;
    loop {
        let access = GENERIC_READ | GENERIC_WRITE;
        // SAFETY: the name ends with a zero.
        let pipe = unsafe {
            owned(CreateFileW(name.as_ptr(), access, 0, std::ptr::null(), OPEN_EXISTING, flags, std::ptr::null_mut()))
        };
        let error = match pipe {
            Ok(pipe) => return Channel::new(pipe).map_err(Failed::NotSent),
            Err(error) => error,
        };
        match error.raw_os_error().map(|code| code as u32) {
            Some(ERROR_FILE_NOT_FOUND) => return Err(Failed::NotRunning),
            Some(ERROR_PIPE_BUSY) => {
                let left = deadline.saturating_duration_since(Instant::now()).as_millis() as u32;
                // Zero would mean the default time of Windows.
                // SAFETY: the name ends with a zero.
                if left == 0 {
                    return Err(Failed::NotSent(io::ErrorKind::TimedOut.into()));
                }
                // SAFETY: as above.
                if unsafe { WaitNamedPipeW(name.as_ptr(), left) } == 0 {
                    return Err(not_waited(io::Error::last_os_error()));
                }
            }
            _ => return Err(Failed::NotSent(error)),
        }
    }
}

/// Why waiting for a busy pipe failed. It does not only fail when the time is up.
fn not_waited(error: io::Error) -> Failed {
    match error.raw_os_error().map(|code| code as u32) {
        Some(ERROR_FILE_NOT_FOUND) => Failed::NotRunning,
        Some(ERROR_SEM_TIMEOUT) => Failed::NotSent(io::ErrorKind::TimedOut.into()),
        _ => Failed::NotSent(error),
    }
}

/// Everything that is looked at before the first byte.
fn check(channel: &Channel, me: &Identity, file: &Path) -> Result<(), Failed> {
    let (owner, integrity) = owner_of(channel.handle()).map_err(Failed::NotSent)?;
    if owner != me.sid || integrity < me.integrity {
        return Err(Failed::NotAllowed("the pipe belongs to somebody else".into()));
    }
    // The process is held until the end, so that its number cannot be given to another one before it is used below.
    let (id, running, _process) = server_of(channel).map_err(Failed::NotSent)?;
    if !is_same_file(&look_at(&running), &look_at(file)) {
        return Err(Failed::NotAllowed("the pipe belongs to another program file".into()));
    }
    // SAFETY: only a number. If it is refused, the window blinks instead of coming to the front.
    unsafe { AllowSetForegroundWindow(id) };
    Ok(())
}

/// What Windows says of a file. Nothing when it cannot be opened.
fn look_at(file: &Path) -> Seen {
    let Ok(file) = std::fs::File::open(file) else { return Seen::default() };
    let handle = file.as_raw_handle();
    // SAFETY: a structure of numbers, for which zero is a value.
    let mut found: FILE_ID_INFO = unsafe { std::mem::zeroed() };
    let (place, size) = ((&raw mut found).cast(), size_of::<FILE_ID_INFO>() as u32);
    // SAFETY: the handle is open, and the size is that of the structure.
    let told = ok(unsafe { GetFileInformationByHandleEx(handle, FileIdInfo, place, size) }).is_ok();
    let identity = told.then_some((found.VolumeSerialNumber, found.FileId.Identifier));
    let mut path = vec![0; 32_768];
    let flags = FILE_NAME_NORMALIZED | VOLUME_NAME_DOS;
    // SAFETY: the handle is open, and the length is that of the buffer.
    let length = unsafe { GetFinalPathNameByHandleW(handle, path.as_mut_ptr(), path.len() as u32, flags) } as usize;
    // Zero for a failure, and the length that is needed when the buffer is too small.
    let final_path = (1..path.len()).contains(&length).then(|| path[..length].to_vec());
    Seen { identity, final_path }
}

/// The process at the other end, its program file, and a handle of it that keeps the number its own.
fn server_of(channel: &Channel) -> io::Result<(u32, std::path::PathBuf, OwnedHandle)> {
    use std::os::windows::ffi::OsStringExt;
    let mut id = 0;
    // SAFETY: the handle is open.
    ok(unsafe { GetNamedPipeServerProcessId(channel.handle(), &mut id) })?;
    // SAFETY: only numbers.
    let process = unsafe { owned(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, id)) }?;
    let mut path = vec![0; 32_768];
    let mut length = path.len() as u32;
    // SAFETY: the length is that of the buffer.
    ok(unsafe { QueryFullProcessImageNameW(raw(&process), 0, path.as_mut_ptr(), &mut length) })?;
    Ok((id, std::ffi::OsString::from_wide(&path[..length as usize]).into(), process))
}

/// Runs a program with one argument and collects what it prints: with `--request` as much as the length in front says,
/// else all until it closes its output. It is not ended: with `--request` it goes on as the window, and so it starts in
/// its own folder and does not hold on to the one of this program. None when what it prints takes too long, is cut off
/// or is too much; two threads and the pipes then stay until it closes them.
fn output(file: &Path, argument: &str, input: Option<Vec<u8>>, limit: Duration) -> io::Result<Option<Vec<u8>>> {
    if !file.is_absolute() {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    let mut child = Command::new(file)
        .arg(argument)
        .current_dir(file.parent().ok_or(io::ErrorKind::InvalidInput)?)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()?;
    let (sending, mut printing) = (child.stdin.take(), child.stdout.take());
    // Not waited for: a program may answer without having read everything.
    let sent = std::thread::Builder::new().spawn(move || {
        if let (Some(mut pipe), Some(input)) = (sending, input) {
            // A program that does not read says so by not answering.
            _ = pipe.write_all(&input);
        }
    });
    let (done, answer) = mpsc::channel();
    let framed = argument == "--request";
    let read = std::thread::Builder::new().spawn(move || {
        // This end is closed as soon as this thread has read it.
        let text = printing.take().and_then(|mut pipe| {
            if framed {
                return frame::receive(MOST, |place| pipe.read_exact(place), || Ok(())).ok().flatten();
            }
            let mut text = Vec::new();
            let read = pipe.take(MOST as u64 + 1).read_to_end(&mut text);
            matches!(read, Ok(length) if length <= MOST).then_some(text)
        });
        _ = done.send(text);
    });
    // The program has started: without the threads there is no answer, which is not the same as nothing sent.
    if sent.is_err() || read.is_err() {
        return Ok(None);
    }
    Ok(answer.recv_timeout(limit).ok().flatten())
}

#[cfg(test)]
mod tests {
    use super::{io, not_waited, Failed, ERROR_FILE_NOT_FOUND, ERROR_SEM_TIMEOUT};

    #[test]
    fn only_a_wait_that_ran_out_counts_as_too_slow() {
        let waited = |code: u32| not_waited(io::Error::from_raw_os_error(code as i32));
        assert!(matches!(waited(ERROR_FILE_NOT_FOUND), Failed::NotRunning));
        assert!(matches!(waited(ERROR_SEM_TIMEOUT), Failed::NotSent(e) if e.kind() == io::ErrorKind::TimedOut));
        // Access denied.
        assert!(matches!(waited(5), Failed::NotSent(e) if e.raw_os_error() == Some(5)));
    }
}
