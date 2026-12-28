//! The two ways a request can take (sections 1 and 7).
mod channel;
mod client;
mod identity;
mod input;
mod server;
#[cfg(test)]
mod tests;

pub use client::{ask, capabilities_of, start_with, Failed};
pub use input::{from_input, Incoming, Reply};
pub use server::{Receiver, Server};

use std::io;
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::time::Duration;

use windows_sys::Win32::Foundation::{HANDLE, INVALID_HANDLE_VALUE};

/// For a whole exchange through the pipe.
const EXCHANGE: Duration = Duration::from_secs(5);

fn ok(result: i32) -> io::Result<()> {
    if result == 0 {
        Err(io::Error::last_os_error())
    } else {
        Ok(())
    }
}

/// # Safety
/// `handle` must be null, invalid, or a handle that nobody else closes.
unsafe fn owned(handle: HANDLE) -> io::Result<OwnedHandle> {
    if handle.is_null() || handle == INVALID_HANDLE_VALUE {
        return Err(io::Error::last_os_error());
    }
    // SAFETY: a real handle, and the caller gives it up.
    Ok(unsafe { OwnedHandle::from_raw_handle(handle) })
}

fn raw(handle: &OwnedHandle) -> HANDLE {
    handle.as_raw_handle()
}

fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain([0]).collect()
}
