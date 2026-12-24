//! Handles that close themselves, and the last error as a value.
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use windows_sys::Win32::Foundation::{GetLastError, HANDLE};

pub type Code = u32;

/// Turns the BOOL of Windows into a result with the reason.
pub fn ok(result: i32) -> Result<(), Code> {
    if result == 0 {
        Err(last())
    } else {
        Ok(())
    }
}

pub fn last() -> Code {
    // SAFETY: only reads a value of this thread.
    unsafe { GetLastError() }
}

/// # Safety
/// `handle` must be null or a handle that nobody else closes.
pub unsafe fn owned(handle: HANDLE) -> Result<OwnedHandle, Code> {
    if handle.is_null() {
        return Err(last());
    }
    // SAFETY: not null, and the caller gives it up.
    Ok(unsafe { OwnedHandle::from_raw_handle(handle) })
}

pub fn raw(handle: &OwnedHandle) -> HANDLE {
    handle.as_raw_handle()
}

/// Text for Windows: UTF-16 with a zero at the end. None when a zero is inside.
pub fn wide(text: &std::ffi::OsStr) -> Option<Vec<u16>> {
    use std::os::windows::ffi::OsStrExt;
    let mut units: Vec<u16> = text.encode_wide().collect();
    if units.contains(&0) {
        return None;
    }
    units.push(0);
    Some(units)
}
