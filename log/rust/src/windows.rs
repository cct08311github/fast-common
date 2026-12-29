//! What only Windows can tell: where in the program a call came from, and errors outside Rust.
use std::io;
use std::os::windows::ffi::OsStrExt;
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::path::{Component, Path, Prefix};
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::OnceLock;

use windows_sys::Win32::Foundation::{EXCEPTION_STACK_OVERFLOW, HMODULE};
use windows_sys::Win32::Security::{
    GetTokenInformation, TokenElevationType, TokenElevationTypeFull, TOKEN_ELEVATION_TYPE, TOKEN_QUERY,
};
use windows_sys::Win32::Storage::FileSystem::GetDriveTypeW;
use windows_sys::Win32::System::Diagnostics::Debug::{
    RtlCaptureStackBackTrace, SetUnhandledExceptionFilter, EXCEPTION_CONTINUE_SEARCH, EXCEPTION_POINTERS,
    LPTOP_LEVEL_EXCEPTION_FILTER,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::System::ProcessStatus::{K32GetModuleInformation, MODULEINFO};
use windows_sys::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};
use windows_sys::Win32::System::WindowsProgramming::DRIVE_REMOTE;

use crate::line::MOST_CALLS;

/// No folder on a server. Needs no access to the folder.
pub fn check(folder: &Path) -> io::Result<()> {
    let Some(Component::Prefix(prefix)) = folder.components().next() else {
        return Err(io::ErrorKind::InvalidInput.into());
    };
    let (Prefix::Disk(letter) | Prefix::VerbatimDisk(letter)) = prefix.kind() else {
        return Err(io::ErrorKind::InvalidInput.into());
    };
    let drive = [u16::from(letter), u16::from(b':'), u16::from(b'\\'), 0];
    // SAFETY: the text ends in zero and lives through the call.
    if unsafe { GetDriveTypeW(drive.as_ptr()) } == DRIVE_REMOTE {
        return Err(io::ErrorKind::PermissionDenied.into());
    }
    if folder.as_os_str().encode_wide().any(|unit| unit == 0) {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    Ok(())
}

/// Whether the program was raised through UAC.
pub fn is_raised() -> io::Result<bool> {
    let mut token = null_mut();
    // SAFETY: the handle of this process needs no closing; the one Windows gives us is owned below.
    if unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) } == 0 {
        return Err(io::Error::last_os_error());
    }
    // SAFETY: a handle that was just opened and is owned nowhere else.
    let token = unsafe { OwnedHandle::from_raw_handle(token) };
    let mut kind: TOKEN_ELEVATION_TYPE = 0;
    let size = size_of::<TOKEN_ELEVATION_TYPE>() as u32;
    // SAFETY: Windows writes one number of this size.
    let is_known = unsafe {
        GetTokenInformation(token.as_raw_handle(), TokenElevationType, (&raw mut kind).cast(), size, &mut 0) != 0
    };
    if is_known {
        Ok(is_full(kind))
    } else {
        Err(io::Error::last_os_error())
    }
}

/// Only a token that UAC has raised is full. Accounts whose rights are not split have the default kind.
fn is_full(kind: TOKEN_ELEVATION_TYPE) -> bool {
    kind == TokenElevationTypeFull
}

/// Where the program lies in memory. Addresses differ from run to run; the distance from its start does not.
pub struct Image {
    base: usize,
    size: usize,
}

impl Image {
    pub fn of_program() -> Self {
        // SAFETY: the program itself stays loaded, and Windows fills in a structure of the size it is told.
        let (base, size) = unsafe {
            let program: HMODULE = GetModuleHandleW(null());
            let mut about: MODULEINFO = std::mem::zeroed();
            match K32GetModuleInformation(GetCurrentProcess(), program, &mut about, size_of::<MODULEINFO>() as u32) {
                0 => (0, 0),
                _ => (about.lpBaseOfDll as usize, about.SizeOfImage as usize),
            }
        };
        Image { base, size }
    }

    pub fn offset(&self, address: usize) -> Option<u32> {
        let offset = address.checked_sub(self.base).filter(|offset| *offset < self.size)?;
        u32::try_from(offset).ok()
    }

    /// The calls that led here, those within the program only.
    pub fn calls(&self) -> impl Iterator<Item = u32> + '_ {
        let mut calls = [null_mut(); 4 * MOST_CALLS];
        // SAFETY: Windows writes at most as many addresses as it is told. They are compared, never followed.
        let count = unsafe { RtlCaptureStackBackTrace(1, calls.len() as u32, calls.as_mut_ptr(), null_mut()) };
        calls.into_iter().take(count.into()).filter_map(|address| self.offset(address as usize))
    }
}

/// Set while an error is being noted. One that happens in the meantime is not.
static NOTING: AtomicBool = AtomicBool::new(false);
static BEFORE: OnceLock<LPTOP_LEVEL_EXCEPTION_FILTER> = OnceLock::new();

pub fn catch_faults() {
    // SAFETY: the function stays for as long as the program runs.
    let before = unsafe { SetUnhandledExceptionFilter(Some(on_fault)) };
    let _ = BEFORE.set(before);
}

unsafe extern "system" fn on_fault(about: *const EXCEPTION_POINTERS) -> i32 {
    // SAFETY: Windows hands over valid structures, or none.
    if let Some(record) = unsafe { about.as_ref().and_then(|about| about.ExceptionRecord.as_ref()) } {
        if !NOTING.swap(true, Ordering::Relaxed) {
            crate::faulted(record.ExceptionCode, record.ExceptionAddress as usize);
            // Next to nothing is left of a stack that has overflowed.
            if record.ExceptionCode != EXCEPTION_STACK_OVERFLOW {
                crate::fault_calls();
            }
            NOTING.store(false, Ordering::Relaxed);
        }
    }
    match BEFORE.get() {
        // SAFETY: the function that was there before, with what Windows gave us.
        Some(Some(before)) => unsafe { before(about) },
        _ => EXCEPTION_CONTINUE_SEARCH,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows_sys::Win32::Security::{TokenElevationTypeDefault, TokenElevationTypeLimited};

    #[test]
    fn only_a_full_token_counts_as_raised() {
        assert!(is_full(TokenElevationTypeFull));
        assert!(!is_full(TokenElevationTypeDefault));
        assert!(!is_full(TokenElevationTypeLimited));
    }

    #[test]
    fn an_offset_is_within_the_program() {
        let image = Image { base: 100, size: 10 };
        for (address, offset) in [(99, None), (100, Some(0)), (109, Some(9)), (110, None)] {
            assert_eq!(image.offset(address), offset, "{address}");
        }
    }
}
