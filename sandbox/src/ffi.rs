//! The same for programs written in C#. The handles belong to the caller afterwards.
use std::ffi::OsString;
use std::os::windows::ffi::OsStringExt;
use std::os::windows::io::IntoRawHandle;
use std::path::Path;

use windows_sys::Win32::Foundation::{ERROR_INVALID_PARAMETER, HANDLE};

use crate::{forget, start, Failure, Kind, Launch, Step};

/// What C# gets back. After a failure all handles are null.
#[repr(C)]
pub struct Started {
    input: HANDLE,
    output: HANDLE,
    process: HANDLE,
    job: HANDLE,
    /// The error number of Windows.
    code: u32,
}

// The numbers of `ContainerKind` in C#.
const _: () = assert!(Kind::Strict as u32 == 0 && Kind::Ordinary as u32 == 1);

/// Only the number of `Ordinary` asks for less protection.
fn kind_of(number: u32) -> Kind {
    if number == Kind::Ordinary as u32 {
        Kind::Ordinary
    } else {
        Kind::Strict
    }
}

/// 0 when the program runs, otherwise the number of the step that failed.
///
/// # Safety
/// `program`, `container` and `folder` must each point to that many UTF-16 units, and `started` to a `Started`. Only
/// `folder` may be null, for none.
// "_2": the numbers of the kinds changed their meaning, so a caller or a library from before has to fail to start.
#[no_mangle]
pub unsafe extern "C" fn fast_sandbox_start_2(
    program: *const u16,
    program_length: usize,
    container: *const u16,
    container_length: usize,
    kind: u32,
    memory: usize,
    folder: *const u16,
    folder_length: usize,
    started: *mut Started,
) -> u32 {
    // SAFETY: promised by the caller.
    let (program, container) = unsafe {
        (std::slice::from_raw_parts(program, program_length), std::slice::from_raw_parts(container, container_length))
    };
    // SAFETY: promised by the caller.
    let folder =
        (!folder.is_null()).then(|| OsString::from_wide(unsafe { std::slice::from_raw_parts(folder, folder_length) }));
    let folder = folder.as_deref().map(Path::new);
    let kind = kind_of(kind);
    let result = match String::from_utf16(container) {
        Ok(container) => {
            let program = OsString::from_wide(program);
            start(&Launch { program: Path::new(&program), container: &container, kind, memory, folder })
        }
        Err(_) => Err(Failure { step: Step::Arguments, code: ERROR_INVALID_PARAMETER }),
    };
    let none = std::ptr::null_mut();
    let (answer, step) = match result {
        Ok(child) => {
            let input = child.input.map_or(none, IntoRawHandle::into_raw_handle);
            let (output, process, job) = (child.output, child.process, child.job);
            let (output, process) = (output.into_raw_handle(), process.into_raw_handle());
            (Started { input, output, process, job: job.into_raw_handle(), code: 0 }, 0)
        }
        Err(e) => (Started { input: none, output: none, process: none, job: none, code: e.code }, e.step as u32),
    };
    // SAFETY: promised by the caller.
    unsafe { started.write(answer) };
    step
}

/// 0 when the container is forgotten, otherwise the error number of Windows.
///
/// # Safety
/// `container` must point to that many UTF-16 units.
#[no_mangle]
pub unsafe extern "C" fn fast_sandbox_forget(container: *const u16, container_length: usize) -> u32 {
    // SAFETY: promised by the caller.
    let container = unsafe { std::slice::from_raw_parts(container, container_length) };
    let result = String::from_utf16(container).map(|name| forget(&name));
    result.map_or(ERROR_INVALID_PARAMETER, |result| result.map_or_else(|e| e.code, |()| 0))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_is_not_asked_for_clearly_is_strict() {
        for (number, kind) in [(0, Kind::Strict), (1, Kind::Ordinary), (2, Kind::Strict), (u32::MAX, Kind::Strict)] {
            assert_eq!(kind_of(number), kind, "{number}");
        }
    }
}
