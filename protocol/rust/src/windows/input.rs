//! What a program does when it is started with `--request`.
use std::fs::File;
use std::io::{self, Read, Write};
use std::os::windows::io::OwnedHandle;
use std::ptr::null_mut;
use std::time::Duration;

use windows_sys::Win32::Foundation::{SetHandleInformation, HANDLE_FLAG_INHERIT};
use windows_sys::Win32::Storage::FileSystem::{GetFileType, FILE_TYPE_PIPE};
use windows_sys::Win32::System::Console::{
    GetStdHandle, SetStdHandle, STD_HANDLE, STD_INPUT_HANDLE, STD_OUTPUT_HANDLE,
};

use super::client::{pass_on, Failed};
use super::{ok, owned, raw, EXCHANGE};
use crate::{Action, Answer, Code, Program, Request, MOST, MOST_WITH_CAPTURE};

/// What came through standard input.
pub enum Incoming {
    /// There is nothing left to do. End with this exit code.
    Done(i32),
    /// This program was not open yet. Give the answer, then show the window.
    Mine(Action, Reply),
}

/// The answer that the caller waits for.
pub struct Reply {
    id: String,
    output: File,
}

impl Reply {
    /// Writes the answer and closes the output, which tells the caller that it is complete.
    pub fn send(mut self, answer: &Answer) {
        // A caller that is gone does not matter to the window.
        _ = self.output.write_all(&answer.to_text(&self.id));
    }
}

/// Reads the request and, when this program is already open, passes it on.
pub fn from_input(program: Program, offered: impl Fn(&str) -> bool) -> Incoming {
    let (Ok(input), Ok(output)) = (standard(STD_INPUT_HANDLE), standard(STD_OUTPUT_HANDLE)) else {
        return Incoming::Done(2);
    };
    // SAFETY: the handle is open.
    if unsafe { GetFileType(raw(&input)) } != FILE_TYPE_PIPE {
        return Incoming::Done(2);
    }
    let reply = |id: String| Reply { id, output: File::from(output) };
    let most = if offered("capture") { MOST_WITH_CAPTURE } else { MOST };
    let mut text = Vec::new();
    if File::from(input).take(most as u64 + 1).read_to_end(&mut text).is_err() {
        return Incoming::Done(2);
    }
    let request = match Request::read(&text, offered) {
        Ok(request) => request,
        Err(refusal) => {
            reply(refusal.id).send(&refusal.code.into());
            return Incoming::Done(0);
        }
    };
    let passed = std::env::current_exe()
        .map_err(Failed::NotSent)
        .and_then(|file| pass_on(program, &file, &text, &request.id, EXCHANGE, Duration::from_secs(2)));
    match passed {
        Err(Failed::NotRunning) => Incoming::Mine(request.action, reply(request.id)),
        Ok(answer) => {
            reply(request.id).send(&answer);
            Incoming::Done(0)
        }
        Err(_) => {
            reply(request.id).send(&Code::BUSY.into());
            Incoming::Done(0)
        }
    }
}

/// Takes standard input or output over: nothing else in this program uses it from now on, and no program started later
/// gets it. Otherwise the caller would never see the end of the answer.
fn standard(which: STD_HANDLE) -> io::Result<OwnedHandle> {
    // SAFETY: only this function takes it, and whoever asks for it later is told that there is none.
    unsafe {
        let handle = GetStdHandle(which);
        ok(SetStdHandle(which, null_mut()))?;
        let handle = owned(handle)?;
        ok(SetHandleInformation(raw(&handle), HANDLE_FLAG_INHERIT, 0))?;
        Ok(handle)
    }
}
