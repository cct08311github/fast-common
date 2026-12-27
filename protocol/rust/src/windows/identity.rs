//! Who a program runs as: the user, the session and the integrity level.
use std::ffi::c_void;
use std::io;
use std::mem::size_of;
use std::os::windows::io::OwnedHandle;
use std::ptr::{null, null_mut};

use windows_sys::Win32::Foundation::{LocalFree, HANDLE};
use windows_sys::Win32::Security::Authorization::{ConvertSidToStringSidW, GetSecurityInfo, SE_KERNEL_OBJECT};
use windows_sys::Win32::Security::{
    GetAce, GetSidSubAuthority, GetSidSubAuthorityCount, GetTokenInformation, RevertToSelf, TokenElevationType,
    TokenElevationTypeFull, TokenIntegrityLevel, TokenSessionId, TokenUser, LABEL_SECURITY_INFORMATION,
    OWNER_SECURITY_INFORMATION, PSID, SYSTEM_MANDATORY_LABEL_ACE, TOKEN_INFORMATION_CLASS, TOKEN_MANDATORY_LABEL,
    TOKEN_QUERY, TOKEN_USER,
};
use windows_sys::Win32::System::Pipes::ImpersonateNamedPipeClient;
use windows_sys::Win32::System::SystemServices::SECURITY_MANDATORY_MEDIUM_RID;
use windows_sys::Win32::System::Threading::{GetCurrentProcess, GetCurrentThread, OpenProcessToken, OpenThreadToken};

use super::{ok, owned, raw};
use crate::Program;

pub struct Identity {
    pub sid: String,
    pub session: u32,
    pub integrity: u32,
    /// Given more rights by User Account Control. Such a program does not talk to others.
    pub raised: bool,
}

impl Identity {
    pub fn of_this_program() -> io::Result<Self> {
        let mut token = null_mut();
        // SAFETY: Windows fills in the pointer.
        ok(unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) })?;
        // SAFETY: just opened for us.
        let token = unsafe { owned(token) }?;
        let user = answer(&token, TokenUser)?;
        // SAFETY: Windows answers with this structure, and the SID it points to is in the same buffer.
        let sid = unsafe { text_of((*user.as_ptr().cast::<TOKEN_USER>()).User.Sid) }?;
        // When Windows does not say, the program counts as raised.
        let raised = number(&token, TokenElevationType).map_or(true, |t| t == TokenElevationTypeFull as u32);
        Ok(Self { sid, session: number(&token, TokenSessionId)?, integrity: integrity(&token)?, raised })
    }

    pub fn pipe(&self, program: Program) -> String {
        format!(r"\\.\pipe\Fast.1.{}.{}.{}.{}", program.name(), self.sid, self.session, self.integrity)
    }
}

/// The integrity level of whoever is at the other end of a pipe that has been read from.
pub fn integrity_of_caller(pipe: HANDLE) -> io::Result<u32> {
    // SAFETY: the handle is open. The caller allows to be identified, not to be acted for.
    ok(unsafe { ImpersonateNamedPipeClient(pipe) })?;
    let mut token = null_mut();
    // SAFETY: Windows fills in the pointer.
    let opened = ok(unsafe { OpenThreadToken(GetCurrentThread(), TOKEN_QUERY, 1, &mut token) });
    // SAFETY: no arguments.
    if unsafe { RevertToSelf() } == 0 {
        // This thread would go on as somebody else.
        std::process::abort();
    }
    opened?;
    // SAFETY: just opened for us.
    integrity(&unsafe { owned(token) }?)
}

/// The owner of a pipe and its integrity level.
pub fn owner_of(pipe: HANDLE) -> io::Result<(String, u32)> {
    let (mut owner, mut label, mut descriptor) = (null_mut(), null_mut(), null_mut());
    let what = OWNER_SECURITY_INFORMATION | LABEL_SECURITY_INFORMATION;
    // SAFETY: Windows fills in the pointers; owner and label point into the descriptor.
    let error = unsafe {
        GetSecurityInfo(pipe, SE_KERNEL_OBJECT, what, &mut owner, null_mut(), null_mut(), &mut label, &mut descriptor)
    };
    if error != 0 {
        return Err(io::Error::from_raw_os_error(error as i32));
    }
    let _descriptor = Local(descriptor);
    let mut level = SECURITY_MANDATORY_MEDIUM_RID as u32;
    // SAFETY: a list from Windows, read while the descriptor is alive.
    if !label.is_null() && unsafe { (*label).AceCount } > 0 {
        let mut entry = null_mut();
        // SAFETY: the list has a first entry, and in this kind of list it is a label.
        ok(unsafe { GetAce(label, 0, &mut entry) })?;
        // SAFETY: as above; the SID starts at that field.
        level = unsafe { last_part((&raw mut (*entry.cast::<SYSTEM_MANDATORY_LABEL_ACE>()).SidStart).cast()) };
    }
    // SAFETY: a SID in the descriptor.
    Ok((unsafe { text_of(owner) }?, level))
}

/// Memory that Windows wants back through LocalFree.
pub struct Local(pub *mut c_void);

impl Drop for Local {
    fn drop(&mut self) {
        // SAFETY: allocated by Windows for the caller, who is the only owner.
        unsafe { LocalFree(self.0) };
    }
}

fn integrity(token: &OwnedHandle) -> io::Result<u32> {
    let label = answer(token, TokenIntegrityLevel)?;
    // SAFETY: Windows answers with this structure, and the SID it points to is in the same buffer.
    Ok(unsafe { last_part((*label.as_ptr().cast::<TOKEN_MANDATORY_LABEL>()).Label.Sid) })
}

/// # Safety
/// `sid` must be a valid SID with at least one part.
unsafe fn last_part(sid: PSID) -> u32 {
    // SAFETY: promised by the caller.
    unsafe { *GetSidSubAuthority(sid, u32::from(*GetSidSubAuthorityCount(sid)) - 1) }
}

/// # Safety
/// `sid` must be a valid SID.
unsafe fn text_of(sid: PSID) -> io::Result<String> {
    let mut text = null_mut();
    // SAFETY: promised by the caller; Windows fills in the pointer.
    ok(unsafe { ConvertSidToStringSidW(sid, &mut text) })?;
    let text = Local(text.cast());
    let start = text.0.cast::<u16>();
    // SAFETY: the text ends with a zero.
    let units = unsafe { std::slice::from_raw_parts(start, (0..).take_while(|i| *start.add(*i) != 0).count()) };
    String::from_utf16(units).map_err(io::Error::other)
}

fn number(token: &OwnedHandle, class: TOKEN_INFORMATION_CLASS) -> io::Result<u32> {
    let (mut value, mut length) = (0u32, 0);
    let place = (&raw mut value).cast();
    // SAFETY: the answer is one 32-bit number.
    ok(unsafe { GetTokenInformation(raw(token), class, place, size_of::<u32>() as u32, &mut length) })?;
    Ok(value)
}

/// An answer of any length, aligned for the pointers in it.
fn answer(token: &OwnedHandle, class: TOKEN_INFORMATION_CLASS) -> io::Result<Vec<*const c_void>> {
    let mut length = 0;
    // SAFETY: with no room, Windows only says how much it needs.
    unsafe { GetTokenInformation(raw(token), class, null_mut(), 0, &mut length) };
    if length == 0 {
        return Err(io::Error::last_os_error());
    }
    let mut buffer: Vec<*const c_void> = vec![null(); (length as usize).div_ceil(size_of::<*const c_void>())];
    // SAFETY: the buffer has at least `length` bytes.
    ok(unsafe { GetTokenInformation(raw(token), class, buffer.as_mut_ptr().cast(), length, &mut length) })?;
    Ok(buffer)
}
