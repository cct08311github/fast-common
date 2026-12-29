//! What a program does when it is started with `--request`.
use std::ffi::{c_char, c_int, CStr};
use std::fs::File;
use std::io::{self, Read, Write};
use std::os::windows::io::OwnedHandle;
use std::ptr::null_mut;
use std::sync::mpsc;
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::{
    FreeLibrary, GetHandleInformation, SetHandleInformation, HANDLE, HANDLE_FLAG_INHERIT,
    HANDLE_FLAG_PROTECT_FROM_CLOSE, HMODULE,
};
use windows_sys::Win32::Storage::FileSystem::{GetFileType, FILE_TYPE_PIPE};
use windows_sys::Win32::System::Console::{
    GetStdHandle, SetStdHandle, STD_ERROR_HANDLE, STD_HANDLE, STD_INPUT_HANDLE, STD_OUTPUT_HANDLE,
};
use windows_sys::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, Process32FirstW, Process32NextW, PROCESSENTRY32W, TH32CS_SNAPPROCESS,
};
use windows_sys::Win32::System::LibraryLoader::{
    GetModuleHandleExW, GetProcAddress, GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
};
use windows_sys::Win32::System::ProcessStatus::K32EnumProcessModules;
use windows_sys::Win32::System::Threading::{GetCurrentProcess, GetStartupInfoW, STARTUPINFOW};

use super::client::{limit, pass_on, Failed};
use super::{ok, owned, raw, EXCHANGE};
use crate::{Action, Answer, Code, Program, Request, MOST, MOST_WITH_CAPTURE};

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

/// The answer that the caller waits for.
pub struct Reply {
    id: String,
    output: File,
}

impl Reply {
    /// Writes the answer and closes the output, which tells the caller that it is complete.
    /// A caller that does not read does not keep this program longer than an exchange may take.
    pub fn send(self, answer: &Answer) {
        let (mut output, text) = (self.output, answer.to_text(&self.id));
        // The write cannot be called off, so it gets a thread, which is left behind when the time is up.
        let (done, written) = mpsc::channel();
        let writing = std::thread::Builder::new().spawn(move || {
            // A caller that is gone does not matter to the window.
            _ = output.write_all(&text);
            drop(output);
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
/// before anything has asked for standard input, output or error: a handle that was got before must not be used any more.
/// What the C runtime has noted of them itself is turned to NUL too.
pub fn from_input(program: Program, offered: impl Fn(&str) -> bool) -> Incoming {
    let start = Instant::now();
    let (Ok(input), Ok(output)) = (take(STD_INPUT_HANDLE), take(STD_OUTPUT_HANDLE)) else {
        return Incoming::Done(2);
    };
    // Before anything can close them.
    leave_shared_error(input, output);
    if leave_runtime_handles(input, output).is_err() {
        return Incoming::Done(2);
    }
    let Ok((input, output)) = owners(input, output) else {
        return Incoming::Done(2);
    };
    // SAFETY: the handle is open.
    if unsafe { GetFileType(raw(&input)) } != FILE_TYPE_PIPE {
        return Incoming::Done(2);
    }
    let reply = |id: String| Reply { id, output: File::from(output) };
    let most = if offered("capture") { MOST_WITH_CAPTURE } else { MOST };
    // A caller that does not close its end must not keep this program. The read cannot be called off, so it gets a
    // thread, which is left behind when the time is up: then there is only to end.
    let (done, read) = mpsc::channel();
    let reading = std::thread::Builder::new().spawn(move || {
        let mut text = Vec::new();
        let read = File::from(input).take(most as u64 + 1).read_to_end(&mut text);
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

/// Takes standard input or output over: nothing else in this program uses it from now on.
fn take(which: STD_HANDLE) -> io::Result<HANDLE> {
    // SAFETY: only this function takes it, and whoever asks for it later is told that there is none.
    unsafe {
        let handle = GetStdHandle(which);
        ok(SetStdHandle(which, null_mut()))?;
        Ok(handle)
    }
}

/// A caller may give one handle as standard output, or input, and as standard error. Its number would go to whatever
/// is opened after it is closed, and an error message with it, so this program then has no standard error.
fn leave_shared_error(input: HANDLE, output: HANDLE) {
    // SAFETY: the handles are only compared, and whoever asks for standard error later is told that there is none.
    unsafe {
        let error = GetStdHandle(STD_ERROR_HANDLE);
        if error == input || error == output {
            // There is nothing to do when this fails.
            _ = SetStdHandle(STD_ERROR_HANDLE, null_mut());
        }
    }
}

// Of the C runtime that this program is linked with.
extern "C" {
    fn _get_osfhandle(number: c_int) -> isize;
    fn _open(path: *const c_char, how: c_int, ...) -> c_int;
    fn _dup2(from: c_int, to: c_int) -> c_int;
    fn _close(number: c_int) -> c_int;
}

type GetOsfhandle = unsafe extern "C" fn(c_int) -> isize;
type Open = unsafe extern "C" fn(*const c_char, c_int, ...) -> c_int;
type Dup2 = unsafe extern "C" fn(c_int, c_int) -> c_int;
type Close = unsafe extern "C" fn(c_int) -> c_int;

/// What it takes to replace a note of one C runtime.
struct Runtime {
    get_osfhandle: GetOsfhandle,
    open: Open,
    dup2: Dup2,
    close: Close,
}

const LINKED: Runtime = Runtime { get_osfhandle: _get_osfhandle, open: _open, dup2: _dup2, close: _close };

/// The C runtime in this module. A module without all four functions is none.
fn runtime_in(module: HMODULE) -> Option<Runtime> {
    // SAFETY: the module is held by the caller, and the name ends with a zero.
    let find = |function: &CStr| unsafe { GetProcAddress(module, function.as_ptr().cast()) };
    type Found = unsafe extern "system" fn() -> isize;
    // SAFETY: the C runtime of Windows declares the four functions like this.
    unsafe {
        Some(Runtime {
            get_osfhandle: std::mem::transmute::<Found, GetOsfhandle>(find(c"_get_osfhandle")?),
            open: std::mem::transmute::<Found, Open>(find(c"_open")?),
            dup2: std::mem::transmute::<Found, Dup2>(find(c"_dup2")?),
            close: std::mem::transmute::<Found, Close>(find(c"_close")?),
        })
    }
}

/// Every module that the process has loaded.
fn modules() -> io::Result<Vec<HMODULE>> {
    let mut modules: Vec<HMODULE> = vec![null_mut(); 256];
    loop {
        let size = std::mem::size_of_val(modules.as_slice()) as u32;
        let mut needed = 0;
        // SAFETY: the list has the size that is said.
        ok(unsafe { K32EnumProcessModules(GetCurrentProcess(), modules.as_mut_ptr(), size, &mut needed) })?;
        let count = needed as usize / size_of::<HMODULE>();
        if needed <= size {
            modules.truncate(count);
            return Ok(modules);
        }
        // Far more than any process has.
        if count > 1 << 16 {
            return Err(io::ErrorKind::OutOfMemory.into());
        }
        // Another thread can load some in between.
        modules.resize(count + 64, null_mut());
    }
}

/// Puts NUL where this C runtime notes one of the two handles, and says whether it did.
fn turn_runtime(runtime: &Runtime, input: HANDLE, output: HANDLE) -> io::Result<bool> {
    let mut turned = false;
    for number in 0..3 {
        // SAFETY: the numbers of standard input, output and error stay open in a C runtime.
        let handle = unsafe { (runtime.get_osfhandle)(number) } as HANDLE;
        // -2 stands for none.
        if handle.is_null() || handle as isize == -1 || handle as isize == -2 || (handle != input && handle != output) {
            continue;
        }
        turn_to_nul(runtime, number, handle)?;
        turned = true;
    }
    Ok(turned)
}

/// Whoever started this program can hand it the handles for its C runtimes, as `_spawn` of the C runtime does. A runtime
/// reads their number first, so none that is loaded from now on notes one of them.
fn forget_handed_on_handles() {
    // SAFETY: a structure of numbers and pointers, for which zero is a value, and Windows fills it in.
    let startup = unsafe {
        let mut startup: STARTUPINFOW = std::mem::zeroed();
        GetStartupInfoW(&mut startup);
        startup
    };
    if startup.cbReserved2 >= 4 && !startup.lpReserved2.is_null() {
        // SAFETY: it points into the parameters of this process, which has room for the number, at any place.
        unsafe { startup.lpReserved2.cast::<u32>().write_unaligned(0) };
    }
}

/// Each C runtime notes the handles of standard input, output and error when it is loaded, and C and C++ code writes
/// through those notes. Where a note of a runtime that the process has loaded holds a handle that is closed later, NUL
/// takes its place. A runtime that is loaded later notes none of the two.
// A DLL that was loaded before and has a runtime inside that it does not export keeps its notes, which cannot be reached
// from here.
fn leave_runtime_handles(input: HANDLE, output: HANDLE) -> io::Result<()> {
    forget_handed_on_handles();
    // A C runtime of a console program sets the standard handles along; they are set back to what they are now.
    // SAFETY: only asked for.
    let error = unsafe { GetStdHandle(STD_ERROR_HANDLE) };
    let mut turned = turn_runtime(&LINKED, input, output)?;
    for found in modules()? {
        let mut held = null_mut();
        // Held, so that no other thread unloads it meanwhile. One that is gone already needs nothing.
        // SAFETY: with this flag the second argument is only an address.
        if unsafe { GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, found.cast(), &mut held) } == 0 {
            continue;
        }
        let done = runtime_in(held).map_or(Ok(false), |runtime| turn_runtime(&runtime, input, output));
        // SAFETY: the reference that was just taken.
        unsafe { FreeLibrary(held) };
        turned |= done?;
    }
    if turned {
        // SAFETY: as in `take`.
        unsafe {
            ok(SetStdHandle(STD_INPUT_HANDLE, null_mut()))?;
            ok(SetStdHandle(STD_OUTPUT_HANDLE, null_mut()))?;
            ok(SetStdHandle(STD_ERROR_HANDLE, error))?;
        }
    }
    Ok(())
}

/// The handle stays open: the C runtime closes it on the way, which is refused while it is protected.
fn turn_to_nul(runtime: &Runtime, number: c_int, handle: HANDLE) -> io::Result<()> {
    // Read only, write only, not inherited and binary, as the C runtime numbers them.
    const READ_ONLY: c_int = 0;
    const WRITE_ONLY: c_int = 1;
    const NO_INHERIT: c_int = 0x80;
    const BINARY: c_int = 0x8000;
    let mut flags = 0;
    // SAFETY: the handle is open, and only its flags are changed.
    unsafe {
        ok(GetHandleInformation(handle, &mut flags))?;
        ok(SetHandleInformation(handle, HANDLE_FLAG_PROTECT_FROM_CLOSE, HANDLE_FLAG_PROTECT_FROM_CLOSE))?;
    }
    let how = if number == 0 { READ_ONLY } else { WRITE_ONLY };
    // SAFETY: the path ends with a zero. The new number is only used here, and `number` is open. The C runtime ignores
    // that it could not close the handle of `number`, which nobody else closes meanwhile.
    let done = unsafe {
        let nul = (runtime.open)(c"NUL".as_ptr(), how | BINARY | NO_INHERIT);
        let done = nul >= 0 && (runtime.dup2)(nul, number) == 0;
        if nul >= 0 {
            (runtime.close)(nul);
        }
        done
    };
    // A handle that stayed protected could not be closed, and the caller would wait for the end of the answer.
    // SAFETY: as above.
    ok(unsafe {
        SetHandleInformation(handle, HANDLE_FLAG_PROTECT_FROM_CLOSE, flags & HANDLE_FLAG_PROTECT_FROM_CLOSE)
    })?;
    if done {
        Ok(())
    } else {
        Err(io::ErrorKind::Other.into())
    }
}

/// One owner for each of the two. Both can be the same handle, which must not be closed twice. No program started later
/// gets either; otherwise the caller would never see the end of the answer.
fn owners(input: HANDLE, output: HANDLE) -> io::Result<(OwnedHandle, OwnedHandle)> {
    // SAFETY: taken over by `take`, so nobody else closes them.
    let first = unsafe { owned(input) }?;
    let second = if output == input {
        first.try_clone()?
    } else {
        // SAFETY: as above, and it is another one.
        unsafe { owned(output) }?
    };
    for handle in [&first, &second] {
        // SAFETY: the handle is open.
        ok(unsafe { SetHandleInformation(raw(handle), HANDLE_FLAG_INHERIT, 0) })?;
    }
    Ok((first, second))
}

#[cfg(test)]
mod tests {
    use std::fs::File;
    use std::os::windows::io::{AsRawHandle, IntoRawHandle};

    use windows_sys::Win32::System::Console::{GetStdHandle, SetStdHandle, STD_ERROR_HANDLE};

    use super::{leave_shared_error, owners, raw};

    /// One test for all of it, as standard error is that of the whole process. What stands in for it is open for reading
    /// only, so that what other tests write meanwhile goes nowhere.
    #[test]
    fn standard_error_is_left_only_when_it_is_one_of_the_two() {
        let files = [(); 3].map(|()| File::open(std::env::current_exe().unwrap()).unwrap());
        let [input, output, other] = [0, 1, 2].map(|i| files[i].as_raw_handle() as _);
        // SAFETY: the handles stay open until the one of the tests is back.
        let mine = unsafe { GetStdHandle(STD_ERROR_HANDLE) };
        let after = [(input, output, output), (input, output, input), (input, input, input), (input, output, other)]
            .map(|(input, output, error)| {
                // SAFETY: as above.
                unsafe { SetStdHandle(STD_ERROR_HANDLE, error) };
                leave_shared_error(input, output);
                // SAFETY: as above.
                unsafe { GetStdHandle(STD_ERROR_HANDLE) }
            });
        // SAFETY: as above.
        unsafe { SetStdHandle(STD_ERROR_HANDLE, mine) };
        assert!(after[..3].iter().all(|error| error.is_null()), "{after:?}");
        assert_eq!(after[3], other);
    }

    #[test]
    fn one_handle_for_both_does_not_get_two_owners() {
        let handle = std::fs::File::open(std::env::current_exe().unwrap()).unwrap().into_raw_handle();
        let (input, output) = owners(handle, handle).unwrap();
        assert_ne!(raw(&input), raw(&output));
    }
}
