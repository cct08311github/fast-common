//! What a program does when it is started with `--request`.
use std::fs::File;
use std::io::{self, Read, Write};
use std::mem::ManuallyDrop;
use std::os::windows::io::{AsRawHandle, FromRawHandle};
use std::ptr::null_mut;
use std::sync::mpsc;
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::{SetHandleInformation, HANDLE_FLAG_INHERIT, INVALID_HANDLE_VALUE};
use windows_sys::Win32::Storage::FileSystem::{GetFileType, FILE_TYPE_PIPE};
use windows_sys::Win32::System::Console::{
    GetStdHandle, SetStdHandle, STD_HANDLE, STD_INPUT_HANDLE, STD_OUTPUT_HANDLE,
};
use windows_sys::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, Process32FirstW, Process32NextW, PROCESSENTRY32W, TH32CS_SNAPPROCESS,
};

use super::client::{limit, pass_on, Failed};
use super::{ok, owned, raw, EXCHANGE};
use crate::{frame, Action, Answer, Code, Program, Request, MOST, MOST_WITH_CAPTURE};

/// What came through standard input.
// Made once in the life of a program, so the room that the request takes does not matter.
#[allow(clippy::large_enum_variant)]
pub enum Incoming {
    /// There is nothing left to do. End with this exit code.
    Done(i32),
    /// This program was not open yet. Give the answer, then show the window. Who asked is not known here, as it did
    /// not come through the pipe.
    Mine(Request, Reply),
}

/// The answer that the caller waits for. It is sent also when the request cannot be carried out. Until then nothing in the
/// program may print, not even a native library.
pub struct Reply {
    id: String,
    output: ManuallyDrop<File>,
}

impl Reply {
    /// Writes the answer with its length in front, which tells the caller where it ends.
    /// A caller that does not read does not keep this program longer than an exchange may take.
    pub fn send(self, answer: &Answer) {
        let (mut output, text) = (self.output, answer.to_text(&self.id));
        // The write cannot be called off, so it gets a thread, which is left behind when the time is up.
        let (done, written) = mpsc::channel();
        let writing = std::thread::Builder::new().spawn(move || {
            // A caller that is gone does not matter to the window.
            _ = frame::length_of(&text)
                .and_then(|length| output.write_all(&length))
                .and_then(|()| output.write_all(&text));
            _ = done.send(());
        });
        // Without a thread there is no answer.
        let Ok(writing) = writing else { return };
        if written.recv_timeout(EXCHANGE).is_ok() {
            _ = writing.join();
        }
    }
}

/// Reads the request and, when this program is already open, passes it on. Call this first when the program starts,
/// before anything has used standard input or output. The program has neither from then on, and keeps both handles open
/// until it ends.
pub fn from_input(program: Program, offered: impl Fn(&str) -> bool) -> Incoming {
    let start = Instant::now();
    let (Ok(input), Ok(output)) = (take(STD_INPUT_HANDLE), take(STD_OUTPUT_HANDLE)) else {
        return Incoming::Done(2);
    };
    // SAFETY: the handle is open.
    if unsafe { GetFileType(input.as_raw_handle()) } != FILE_TYPE_PIPE {
        return Incoming::Done(2);
    }
    let reply = |id: String| Reply { id, output };
    let most = if offered("capture") { MOST_WITH_CAPTURE } else { MOST };
    // A caller that does not close its end must not keep this program. The read cannot be called off, so it gets a
    // thread, which is left behind when the time is up: then there is only to end.
    let (done, read) = mpsc::channel();
    let reading = std::thread::Builder::new().spawn(move || {
        let mut text = Vec::new();
        let read = (&*input).take(most as u64 + 1).read_to_end(&mut text);
        _ = done.send(read.map(|_| text));
    });
    let Ok(reading) = reading else {
        return Incoming::Done(2);
    };
    let Ok(Ok(text)) = read.recv_timeout(EXCHANGE.saturating_sub(start.elapsed())) else {
        return Incoming::Done(2);
    };
    // It has nothing left to do, and is gone before this program goes on as the window.
    _ = reading.join();
    let request = match Request::read(&text, offered) {
        Ok(request) => request,
        Err(refusal) => {
            reply(refusal.id).send(&refusal.code.into());
            return Incoming::Done(0);
        }
    };
    let passed = std::env::current_exe()
        .map_err(Failed::NotSent)
        .and_then(|file| pass_on(program, &file, &text, &request.id, limit(&request), Duration::from_secs(2)));
    match passed {
        // A raised one has no pipe: it may run all the same, and would stay unlocked.
        Err(Failed::NotRunning) if matches!(request.action, Action::Lock {}) && another_one_runs().unwrap_or(true) => {
            reply(request.id).send(&Code::BUSY.into());
            Incoming::Done(0)
        }
        Err(Failed::NotRunning) => {
            let reply = reply(request.id.clone());
            Incoming::Mine(request, reply)
        }
        Ok(answer) => {
            reply(request.id).send(&answer);
            Incoming::Done(0)
        }
        // Only here something was sent: the caller must not take it for refused.
        Err(Failed::NoAnswer) => {
            reply(request.id).send(&Code::NO_ANSWER.into());
            Incoming::Done(0)
        }
        Err(_) => {
            reply(request.id).send(&Code::BUSY.into());
            Incoming::Done(0)
        }
    }
}

/// Whether another process with the file name of this program runs.
fn another_one_runs() -> io::Result<bool> {
    let file = std::env::current_exe()?;
    let name = file.file_name().ok_or(io::ErrorKind::NotFound)?.to_string_lossy().to_lowercase();
    // SAFETY: a new handle that only this function closes.
    let processes = unsafe { owned(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)) }?;
    // SAFETY: a structure of numbers, for which zero is a value.
    let mut entry: PROCESSENTRY32W = unsafe { std::mem::zeroed() };
    entry.dwSize = size_of::<PROCESSENTRY32W>() as u32;
    // SAFETY: the handle is open, and the size is set.
    ok(unsafe { Process32FirstW(raw(&processes), &mut entry) })?;
    loop {
        let length = entry.szExeFile.iter().position(|&unit| unit == 0).unwrap_or(entry.szExeFile.len());
        let found = String::from_utf16_lossy(&entry.szExeFile[..length]).to_lowercase();
        if entry.th32ProcessID != std::process::id() && found == name {
            return Ok(true);
        }
        // SAFETY: as above.
        if unsafe { Process32NextW(raw(&processes), &mut entry) } == 0 {
            return Ok(false);
        }
    }
}

/// Takes standard input or output over: code that asks for it later is told that there is none, and no program started
/// later gets it.
///
/// The handle is never closed. C runtimes and other libraries in the program note its number by themselves, and once the
/// number of a closed handle belongs to a file, what they write would end up in that file.
fn take(which: STD_HANDLE) -> io::Result<ManuallyDrop<File>> {
    // SAFETY: only this function takes it, and whoever asks for it later is told that there is none.
    let handle = unsafe {
        let handle = GetStdHandle(which);
        ok(SetStdHandle(which, null_mut()))?;
        handle
    };
    if handle.is_null() || handle == INVALID_HANDLE_VALUE {
        return Err(io::ErrorKind::NotFound.into());
    }
    // SAFETY: only its flags are changed.
    ok(unsafe { SetHandleInformation(handle, HANDLE_FLAG_INHERIT, 0) })?;
    // SAFETY: an open handle, which is never closed here.
    Ok(ManuallyDrop::new(unsafe { File::from_raw_handle(handle) }))
}
