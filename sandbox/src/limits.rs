//! What is asked of Windows when the program is created, and the proof afterwards that it was granted.
use std::ffi::c_void;
use std::mem::size_of;
use std::os::windows::io::OwnedHandle;
use std::ptr::{null, null_mut};
use std::sync::{Mutex, PoisonError};
use std::time::Duration;

use windows_sys::Win32::Foundation::{
    LocalFree, ERROR_ACCESS_DENIED, ERROR_ALREADY_EXISTS, ERROR_BUSY, ERROR_INVALID_ACL, ERROR_INVALID_DATA,
    ERROR_NOT_SUPPORTED, GENERIC_ALL, GENERIC_EXECUTE, GENERIC_READ, WAIT_ABANDONED, WAIT_OBJECT_0, WAIT_TIMEOUT,
};
use windows_sys::Win32::Security::Authorization::{
    ConvertSidToStringSidW, ConvertStringSecurityDescriptorToSecurityDescriptorW, ConvertStringSidToSidW,
    GetSecurityInfo, SetEntriesInAclW, SetSecurityInfo, EXPLICIT_ACCESS_W, GRANT_ACCESS, NO_MULTIPLE_TRUSTEE,
    SDDL_REVISION_1, SE_FILE_OBJECT, TRUSTEE_IS_SID, TRUSTEE_IS_UNKNOWN, TRUSTEE_W,
};
use windows_sys::Win32::Security::Isolation::{CreateAppContainerProfile, DeleteAppContainerProfile};
use windows_sys::Win32::Security::{
    AccessCheck, DuplicateTokenEx, EqualSid, FreeSid, GetAce, GetTokenInformation, SecurityIdentification,
    TokenAppContainerSid, TokenCapabilities, TokenImpersonation, TokenIsAppContainer, TokenUser, ACCESS_ALLOWED_ACE,
    ACL, CONTAINER_INHERIT_ACE, DACL_SECURITY_INFORMATION, GENERIC_MAPPING, INHERITED_ACE, INHERIT_ONLY_ACE,
    NO_PROPAGATE_INHERIT_ACE, OBJECT_INHERIT_ACE, PRIVILEGE_SET, PSID, SUB_CONTAINERS_AND_OBJECTS_INHERIT,
    TOKEN_APPCONTAINER_INFORMATION, TOKEN_DUPLICATE, TOKEN_GROUPS, TOKEN_INFORMATION_CLASS, TOKEN_QUERY, TOKEN_USER,
};
use windows_sys::Win32::Storage::FileSystem::{
    GetVolumeInformationByHandleW, FILE_GENERIC_EXECUTE, FILE_GENERIC_READ, READ_CONTROL, WRITE_DAC,
};
use windows_sys::Win32::System::JobObjects::{
    CreateJobObjectW, IsProcessInJob, JobObjectExtendedLimitInformation, SetInformationJobObject,
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION, JOB_OBJECT_LIMIT_ACTIVE_PROCESS, JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION,
    JOB_OBJECT_LIMIT_JOB_MEMORY, JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
};
use windows_sys::Win32::System::SystemServices::{
    ACCESS_ALLOWED_ACE_TYPE, ACCESS_DENIED_ACE_TYPE, ACCESS_DENIED_CALLBACK_ACE_TYPE, FILE_PERSISTENT_ACLS,
};
use windows_sys::Win32::System::Threading::{
    CreateMutexW, GetCurrentProcess, GetProcessMitigationPolicy, OpenProcessToken, ProcessChildProcessPolicy,
    ProcessDynamicCodePolicy, ProcessExtensionPointDisablePolicy, ProcessImageLoadPolicy,
    ProcessSystemCallDisablePolicy, ReleaseMutex, WaitForSingleObject, PROCESS_MITIGATION_POLICY,
};

use crate::win::{last, ok, owned, raw, Code};

/// One hex digit for each protection; 1 is "always on". From `UpdateProcThreadAttribute` of Windows.
pub const MITIGATIONS: u64 = 0x1 // Data is never run, with the old exceptions switched off.
    | 1 << 12 // End on a damaged heap.
    | 1 << 16 // Random addresses,
    | 1 << 20 // from the whole range.
    | 1 << 24 // End on a wrong handle.
    | 1 << 28 // No system calls for windows and graphics: no screen, no clipboard.
    | 1 << 32 // No old-style plug-ins of other programs.
    | 1 << 36 // No new code at run time.
    | 1 << 48 // No fonts from outside.
    | 1 << 52 // No libraries from the network,
    | 1 << 56 // none written by programs with few rights,
    | 1 << 60; // and those of Windows first.

/// Why a folder gets no right.
#[derive(Debug)]
pub enum Refused {
    /// It is not a folder that may be opened to a container.
    NotOwn,
    Failed(Code),
}

impl From<Code> for Refused {
    fn from(code: Code) -> Self {
        Self::Failed(code)
    }
}

/// The identity of a container. It follows from the name alone.
pub struct Container(PSID);

/// Failures of these functions carry the error number of Windows in their lower half.
fn code(result: i32) -> Result<(), Code> {
    match result as u32 {
        0..=0x7FFF_FFFF => Ok(()),
        failed if failed >> 16 == 0x8007 => Err(failed & 0xFFFF),
        failed => Err(failed),
    }
}

/// Whether the drive of what is open keeps rules about who may read it. Asking needs no right beyond the handle.
fn keeps_rules(folder: &OwnedHandle) -> Result<bool, Code> {
    let mut flags = 0;
    // SAFETY: the handle is open, and only the flags are asked for.
    ok(unsafe {
        GetVolumeInformationByHandleW(raw(folder), null_mut(), 0, null_mut(), null_mut(), &mut flags, null_mut(), 0)
    })?;
    Ok(flags & FILE_PERSISTENT_ACLS != 0)
}

impl Container {
    /// Windows starts nothing in a container that it has no profile of: a folder and a registry key of the user, which
    /// only containers with this name can reach. Each start makes a new one, so that nothing of the document before is
    /// left. The caller makes sure that no program runs in the container.
    pub fn fresh(name: &[u16]) -> Result<Self, Code> {
        // Making two at the same moment fails now and then, also in another program.
        static TURN: Mutex<()> = Mutex::new(());
        const TRIES: u32 = 5;
        let _turn = TURN.lock().unwrap_or_else(PoisonError::into_inner);
        let (mut sid, text) = (null_mut(), name.as_ptr());
        let mut left = TRIES;
        loop {
            let made = Self::forget(name).and_then(|()| {
                // SAFETY: the name ends with a zero, and Windows fills in the pointer.
                code(unsafe { CreateAppContainerProfile(text, text, text, null(), 0, &mut sid) })
            });
            left -= 1;
            match made {
                Ok(()) => return Ok(Self(sid)),
                Err(error) if left == 0 => return Err(error),
                Err(_) => std::thread::sleep(Duration::from_millis(20)),
            }
        }
    }

    /// Deletes the profile.
    pub fn forget(name: &[u16]) -> Result<(), Code> {
        // SAFETY: the name ends with a zero.
        code(unsafe { DeleteAppContainerProfile(name.as_ptr()) })
    }

    pub fn sid(&self) -> PSID {
        self.0
    }

    /// Lets programs in this container read a folder and what is in it, unless they already may. `open` gives the folder
    /// with these rights, after it has made sure that it may be opened to a container; its rules are read and written
    /// through that handle, so another folder that takes its place on the path gets nothing.
    ///
    /// Where the drive keeps no rules, as FAT32 and exFAT, none are read or written. A program in an ordinary container
    /// reads there as it is; one in a strict container reads nothing, so it is refused with ERROR_NOT_SUPPORTED. That is
    /// asked of every handle, as the path may lead to another drive by the next one.
    ///
    /// A folder without a list of rules (a NULL DACL) is ERROR_INVALID_ACL: a container reads nothing there, and a list
    /// with only its entry would shut everybody else out.
    pub fn may_read(&self, open: impl Fn(u32) -> Result<OwnedHandle, Refused>, strict: bool) -> Result<(), Refused> {
        // Windows opens the folders of programs to all containers, and there this program may not change anything.
        let all = sid(if strict { "S-1-15-2-2" } else { "S-1-15-2-1" })?;
        let read = |access| {
            let folder = open(access)?;
            if !keeps_rules(&folder)? {
                // Nothing to read or to change, which is None.
                return if strict { Err(Refused::Failed(ERROR_NOT_SUPPORTED)) } else { Ok(None) };
            }
            let rules = Rules::of(&folder)?;
            Ok::<_, Refused>(Some((folder, rules)))
        };
        // Without a turn first: what needs no change needs no waiting for one.
        let Some((_, rules)) = read(READ_CONTROL)? else { return Ok(()) };
        if rules.suffice(self.0, all.0)? {
            return Ok(());
        }
        let _turn = Turn::take()?;
        // Read again: another program may have changed them in the meantime.
        let Some((_, rules)) = read(READ_CONTROL)? else { return Ok(()) };
        if rules.suffice(self.0, all.0)? {
            return Ok(());
        }
        let Some((folder, rules)) = read(READ_CONTROL | WRITE_DAC)? else { return Ok(()) };
        // Whoever takes no turns may have changed them since the last look.
        if rules.suffice(self.0, all.0)? {
            return Ok(());
        }
        widen_until_kept(
            rules,
            |rules| widen(&folder, rules.list, self.0),
            // Through the same handle. A refusal from further up stays beside the entry, so it is not asked about here.
            || {
                let now = Rules::of(&folder)?;
                let kept = now.kept(self.0, all.0)?;
                Ok((now, kept))
            },
        )?;
        Ok(())
    }
}

/// Adds to these rules of an open folder that the container may read it and what is in it.
fn widen(folder: &OwnedHandle, list: *const ACL, container: PSID) -> Result<(), Code> {
    let entry = EXPLICIT_ACCESS_W {
        grfAccessPermissions: READ,
        grfAccessMode: GRANT_ACCESS,
        grfInheritance: SUB_CONTAINERS_AND_OBJECTS_INHERIT,
        Trustee: TRUSTEE_W {
            pMultipleTrustee: null_mut(),
            MultipleTrusteeOperation: NO_MULTIPLE_TRUSTEE,
            TrusteeForm: TRUSTEE_IS_SID,
            TrusteeType: TRUSTEE_IS_UNKNOWN,
            ptstrName: container.cast(),
        },
    };
    let mut wider = null_mut();
    // SAFETY: one entry, and Windows allocates the new list.
    done(unsafe { SetEntriesInAclW(1, &entry, list, &mut wider) })?;
    let wider = Local(wider.cast());
    // SAFETY: the handle is open, and the list is alive.
    done(unsafe {
        SetSecurityInfo(
            raw(folder),
            SE_FILE_OBJECT,
            DACL_SECURITY_INFORMATION,
            null_mut(),
            null_mut(),
            wider.0.cast(),
            null(),
        )
    })
}

/// Writes the wider rules and looks whether they are there. Another user takes turns of their own, so their program can
/// write what it had read before over what was just written. Then once more, from what is there by now.
fn widen_until_kept<R>(
    mut rules: R,
    mut write: impl FnMut(&R) -> Result<(), Code>,
    mut look: impl FnMut() -> Result<(R, bool), Code>,
) -> Result<(), Code> {
    for _ in 0..2 {
        write(&rules)?;
        let (now, kept) = look()?;
        if kept {
            return Ok(());
        }
        rules = now;
    }
    Err(ERROR_BUSY)
}

impl Drop for Container {
    fn drop(&mut self) {
        // SAFETY: made by CreateAppContainerProfile, which asks for this.
        unsafe { FreeSid(self.0) };
    }
}

/// Who may do what with a folder, as it was when it was read.
struct Rules {
    /// Points into the descriptor. Null when the folder has no list, which leaves it open.
    list: *mut ACL,
    _descriptor: Local,
}

impl Rules {
    fn of(folder: &OwnedHandle) -> Result<Self, Code> {
        let (mut descriptor, mut list) = (null_mut(), null_mut());
        // SAFETY: the handle is open, and Windows fills in the pointers.
        done(unsafe {
            GetSecurityInfo(
                raw(folder),
                SE_FILE_OBJECT,
                DACL_SECURITY_INFORMATION,
                null_mut(),
                null_mut(),
                &mut list,
                null_mut(),
                &mut descriptor,
            )
        })?;
        Ok(Self { list, _descriptor: Local(descriptor) })
    }

    /// What `reads_already` says of the list. Without one there is nothing that could be widened.
    fn read(&self, container: PSID, all: PSID) -> Result<(bool, bool), Code> {
        if self.list.is_null() {
            return Err(ERROR_INVALID_ACL);
        }
        reads_already(self.list, container, all)
    }

    /// Whether what was written is still there and lets the container read. What others give it, such as entries from
    /// further up, can be there without its own.
    fn kept(&self, container: PSID, all: PSID) -> Result<bool, Code> {
        let (granted, _) = self.read(container, all)?;
        Ok(granted && self.read(container, container)?.0)
    }

    fn suffice(&self, container: PSID, all: PSID) -> Result<bool, Code> {
        let (granted, refused) = self.read(container, all)?;
        Ok(granted && !refused)
    }
}

/// The rules of a folder are read, widened and written back. Without taking turns, one of two programs that do this at
/// the same time would undo what the other has added.
struct Turn(OwnedHandle);

impl Turn {
    fn take() -> Result<Self, Code> {
        const PATIENCE: u32 = 5000;
        let name = global(&format!("Folder.{}", user()?));
        // SAFETY: the name ends with a zero.
        let mutex = match unsafe { owned(CreateMutexW(null(), 0, name.as_ptr())) } {
            // Made by a program of the user with more rights, or by somebody else who took the name first.
            Err(ERROR_ACCESS_DENIED) => return Err(ERROR_BUSY),
            mutex => mutex?,
        };
        // SAFETY: the handle is open.
        match unsafe { WaitForSingleObject(raw(&mutex), PATIENCE) } {
            // Abandoned: its owner has ended, and the turn is ours. The rules are read only now.
            WAIT_OBJECT_0 | WAIT_ABANDONED => Ok(Self(mutex)),
            WAIT_TIMEOUT => Err(ERROR_BUSY),
            _ => Err(last()),
        }
    }
}

impl Drop for Turn {
    fn drop(&mut self) {
        // SAFETY: taken by this thread in `take`.
        unsafe { ReleaseMutex(raw(&self.0)) };
    }
}

/// A name that holds for all sessions of the computer.
fn global(rest: &str) -> Vec<u16> {
    format!("Global\\Fast.Sandbox.{rest}").encode_utf16().chain([0]).collect()
}

/// The identity of the user as text. Container profiles belong to one user, so these names do as well: users do not
/// keep each other out.
fn user() -> Result<String, Code> {
    let mut token = null_mut();
    // SAFETY: the handle of this process needs no closing, and Windows fills in the pointer.
    ok(unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) })?;
    // SAFETY: just opened for us.
    let token = unsafe { owned(token) }?;
    let user = answer(&token, TokenUser)?;
    let mut text = null_mut();
    // SAFETY: Windows answers with this structure; the identity it points to is in the same buffer.
    ok(unsafe { ConvertSidToStringSidW((*user.as_ptr().cast::<TOKEN_USER>()).User.Sid, &mut text) })?;
    let _text = Local(text.cast());
    // SAFETY: Windows ends the text with a zero.
    let length = (0..).take_while(|&i| unsafe { *text.add(i) } != 0).count();
    // SAFETY: that many units come before the zero.
    String::from_utf16(unsafe { std::slice::from_raw_parts(text, length) }).map_err(|_| ERROR_INVALID_DATA)
}

const READ: u32 = FILE_GENERIC_READ | FILE_GENERIC_EXECUTE;
/// The same as Windows writes it into rules that are only for what is inside.
const ANY_READ: u32 = GENERIC_READ | GENERIC_EXECUTE;

/// Whether the container may already read the folder itself and everything in it, through its own identity or the group
/// `all`. One rule may give one part and another the rest. The first answer is whether the rules that allow cover all of
/// it, the second whether a rule from further up refuses `all` a part; only without one may the container read. A rule
/// that refuses the container itself is ERROR_ACCESS_DENIED: granting it the right would take that refusal away. So is
/// one that was set on this folder and refuses `all` the folder or what is in it: it would still hold after granting the
/// right.
fn reads_already(rules: *const ACL, container: PSID, all: PSID) -> Result<(bool, bool), Code> {
    let (mut folder, mut files, mut folders, mut refused) = (false, false, false, false);
    // SAFETY: a list that Windows has given us.
    let count = u32::from(unsafe { (*rules).AceCount });
    for index in 0..count {
        let mut entry = null_mut();
        // SAFETY: as above, and the index is inside the list.
        ok(unsafe { GetAce(rules, index, &mut entry) })?;
        let entry = entry.cast::<ACCESS_ALLOWED_ACE>();
        // SAFETY: every entry begins with this header.
        let header = unsafe { (*entry).Header };
        let kind = u32::from(header.AceType);
        let denies = kind == ACCESS_DENIED_ACE_TYPE || kind == ACCESS_DENIED_CALLBACK_ACE_TYPE;
        if !denies && kind != ACCESS_ALLOWED_ACE_TYPE {
            continue;
        }
        // SAFETY: an entry of these kinds has a mask and then the identity.
        let (mask, whom) = unsafe { ((*entry).Mask, (&raw const (*entry).SidStart).cast_mut().cast()) };
        // SAFETY: all three are identities.
        let (own, group) = unsafe { (EqualSid(whom, container) != 0, EqualSid(whom, all) != 0) };
        if !own && !group {
            continue;
        }
        if denies {
            if mask & (READ | ANY_READ | GENERIC_ALL) != 0 {
                let flags = u32::from(header.AceFlags);
                // One from further up gives way to what is set here.
                if own || flags & INHERITED_ACE == 0 {
                    return Err(ERROR_ACCESS_DENIED);
                }
                refused = true;
            }
        } else if mask & READ == READ || mask & ANY_READ == ANY_READ || mask & GENERIC_ALL != 0 {
            let flags = u32::from(header.AceFlags);
            folder |= flags & INHERIT_ONLY_ACE == 0;
            // Otherwise it stops at what is directly inside.
            if flags & NO_PROPAGATE_INHERIT_ACE == 0 {
                files |= flags & OBJECT_INHERIT_ACE != 0;
                folders |= flags & CONTAINER_INHERIT_ACE != 0;
            }
        }
    }
    Ok((folder && files && folders, refused))
}

/// Something that Windows has allocated for us with LocalAlloc.
struct Local(*mut c_void);

impl Drop for Local {
    fn drop(&mut self) {
        // SAFETY: nobody else frees it.
        unsafe { LocalFree(self.0) };
    }
}

fn sid(text: &str) -> Result<Local, Code> {
    let text: Vec<u16> = text.encode_utf16().chain([0]).collect();
    let mut sid = null_mut();
    // SAFETY: the text ends with a zero, and Windows fills in the pointer.
    ok(unsafe { ConvertStringSidToSidW(text.as_ptr(), &mut sid) })?;
    Ok(Local(sid))
}

/// Some functions answer with the error number itself.
fn done(result: u32) -> Result<(), Code> {
    if result == 0 {
        Ok(())
    } else {
        Err(result)
    }
}

/// A job for one process that ends with the last handle to it. Its name keeps a container to one program at a time, also
/// when several tools or sessions of the user use the same one: whoever comes second is told that it is busy. The name is
/// in lower case, as Windows takes container names without regard to case. It has no limits on the user interface: with those,
/// Windows does not allow a job inside another job, and there would be no start where one already exists.
pub fn job(container: &str, memory: usize) -> Result<OwnedHandle, Code> {
    let name = global(&format!("{}.{}", user()?, container.to_ascii_lowercase()));
    // SAFETY: the name ends with a zero.
    let job = match unsafe { owned(CreateJobObjectW(null(), name.as_ptr())) } {
        // Made by a program of the user with more rights, or by somebody else who took the name first.
        Err(ERROR_ACCESS_DENIED) => return Err(ERROR_BUSY),
        job => job?,
    };
    if last() == ERROR_ALREADY_EXISTS {
        return Err(ERROR_BUSY);
    }
    // SAFETY: a structure of numbers, for which zero means "not set".
    let mut limits: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = unsafe { std::mem::zeroed() };
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_ACTIVE_PROCESS
        | JOB_OBJECT_LIMIT_JOB_MEMORY
        | JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        | JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION;
    limits.BasicLimitInformation.ActiveProcessLimit = 1;
    limits.JobMemoryLimit = memory;
    let size = size_of::<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>() as u32;
    // SAFETY: the pointer and the size describe `limits`.
    ok(unsafe {
        SetInformationJobObject(raw(&job), JobObjectExtendedLimitInformation, (&raw const limits).cast(), size)
    })?;
    Ok(job)
}

pub fn check_job(process: &OwnedHandle, job: &OwnedHandle) -> Result<(), Code> {
    let mut inside = 0;
    // SAFETY: both handles are open.
    ok(unsafe { IsProcessInJob(raw(process), raw(job), &mut inside) })?;
    confirm(inside != 0)
}

pub fn check_container(process: &OwnedHandle, container: &Container, strict: bool) -> Result<(), Code> {
    let mut token = null_mut();
    // SAFETY: the handle is open, and Windows fills in the pointer.
    ok(unsafe { OpenProcessToken(raw(process), TOKEN_QUERY | TOKEN_DUPLICATE, &mut token) })?;
    // SAFETY: just opened for us.
    let token = unsafe { owned(token) }?;

    confirm(number(&token, TokenIsAppContainer)? != 0)?;
    let sid = answer(&token, TokenAppContainerSid)?;
    // SAFETY: Windows answers with this structure; the text it points to is in the same buffer.
    let sid = unsafe { (*sid.as_ptr().cast::<TOKEN_APPCONTAINER_INFORMATION>()).TokenAppContainer };
    // SAFETY: neither is null.
    confirm(!sid.is_null() && unsafe { EqualSid(sid, container.sid()) } != 0)?;
    let capabilities = answer(&token, TokenCapabilities)?;
    // SAFETY: as above.
    confirm(unsafe { (*capabilities.as_ptr().cast::<TOKEN_GROUPS>()).GroupCount } == 0)?;
    if strict {
        // The answer of Windows to the direct question is not reliable, so this tries it out. The second line shows that
        // the first one is not refused for another reason.
        confirm(!may_open(&token, "S-1-15-2-1")?)?; // Open to all containers.
        confirm(may_open(&token, "S-1-15-2-2")?)?; // Open to the strict ones as well.
    }
    Ok(())
}

pub fn check_mitigations(process: &OwnedHandle) -> Result<(), Code> {
    // The lowest bit of each is "on", except for loading: no network, no low label, those of Windows first.
    for (policy, wanted) in [
        (ProcessSystemCallDisablePolicy, 0x1),
        (ProcessDynamicCodePolicy, 0x1),
        (ProcessExtensionPointDisablePolicy, 0x1),
        (ProcessImageLoadPolicy, 0x7),
        (ProcessChildProcessPolicy, 0x1),
    ] {
        confirm(mitigation(process, policy)? & wanted == wanted)?;
    }
    Ok(())
}

fn mitigation(process: &OwnedHandle, policy: PROCESS_MITIGATION_POLICY) -> Result<u32, Code> {
    let mut flags = 0u32;
    // SAFETY: each policy that is asked for is one 32-bit number.
    ok(unsafe { GetProcessMitigationPolicy(raw(process), policy, (&raw mut flags).cast(), size_of::<u32>()) })?;
    Ok(flags)
}

/// Whether a program with this token could open something that everyone and this group may open.
fn may_open(token: &OwnedHandle, group: &str) -> Result<bool, Code> {
    let mut copy = null_mut();
    // SAFETY: the handle is open, and Windows fills in the pointer.
    ok(unsafe {
        DuplicateTokenEx(raw(token), TOKEN_QUERY, null(), SecurityIdentification, TokenImpersonation, &mut copy)
    })?;
    // SAFETY: just made for us.
    let copy = unsafe { owned(copy) }?;
    let rules: Vec<u16> = format!("O:SYG:SYD:(A;;0x1;;;WD)(A;;0x1;;;{group})").encode_utf16().chain([0]).collect();
    let mut descriptor = null_mut();
    // SAFETY: the text ends with a zero, and Windows fills in the pointer.
    ok(unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            rules.as_ptr(),
            SDDL_REVISION_1,
            &mut descriptor,
            null_mut(),
        )
    })?;
    let descriptor = Local(descriptor);
    let kinds = GENERIC_MAPPING { GenericRead: 1, GenericWrite: 2, GenericExecute: 4, GenericAll: 7 };
    // SAFETY: a structure of numbers.
    let mut used: PRIVILEGE_SET = unsafe { std::mem::zeroed() };
    let (mut room, mut granted, mut allowed) = (size_of::<PRIVILEGE_SET>() as u32, 0, 0);
    // SAFETY: everything pointed to is alive, and the room is that of `used`.
    let asked = ok(unsafe {
        AccessCheck(descriptor.0, raw(&copy), 1, &kinds, &mut used, &mut room, &mut granted, &mut allowed)
    });
    asked.map(|()| allowed != 0)
}

fn number(token: &OwnedHandle, class: TOKEN_INFORMATION_CLASS) -> Result<u32, Code> {
    let (mut value, mut length) = (0u32, 0);
    // SAFETY: the answer is one 32-bit number.
    ok(unsafe {
        GetTokenInformation(raw(token), class, (&raw mut value).cast(), size_of::<u32>() as u32, &mut length)
    })?;
    Ok(value)
}

/// An answer of any length, aligned for the pointers in it.
fn answer(token: &OwnedHandle, class: TOKEN_INFORMATION_CLASS) -> Result<Vec<*const c_void>, Code> {
    let mut length = 0;
    // SAFETY: with no room, Windows only says how much it needs.
    unsafe { GetTokenInformation(raw(token), class, null_mut(), 0, &mut length) };
    if length == 0 {
        return Err(last());
    }
    let mut buffer: Vec<*const c_void> = vec![null(); (length as usize).div_ceil(size_of::<*const c_void>()).max(2)];
    // SAFETY: the buffer has at least `length` bytes.
    ok(unsafe { GetTokenInformation(raw(token), class, buffer.as_mut_ptr().cast(), length, &mut length) })?;
    Ok(buffer)
}

fn confirm(holds: bool) -> Result<(), Code> {
    if holds {
        Ok(())
    } else {
        Err(ERROR_INVALID_DATA)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::os::windows::fs::OpenOptionsExt;
    use std::path::Path;
    use windows_sys::Win32::Security::{GetSecurityDescriptorDacl, PROTECTED_DACL_SECURITY_INFORMATION};
    use windows_sys::Win32::Storage::FileSystem::FILE_FLAG_BACKUP_SEMANTICS;

    const OWN: &str = "S-1-15-2-100-200-300-400-500-600-700";
    const ALL: &str = "S-1-15-2-2";

    /// What these rules, in the text form of Windows, say to the container.
    fn ask(rules: &str) -> Result<bool, Code> {
        parts(rules).map(|(granted, refused)| granted && !refused)
    }

    fn parts(rules: &str) -> Result<(bool, bool), Code> {
        let text: Vec<u16> = format!("D:{rules}").encode_utf16().chain([0]).collect();
        let mut descriptor = null_mut();
        // SAFETY: the text ends with a zero, and Windows fills in the pointer.
        ok(unsafe {
            ConvertStringSecurityDescriptorToSecurityDescriptorW(
                text.as_ptr(),
                SDDL_REVISION_1,
                &mut descriptor,
                null_mut(),
            )
        })?;
        let descriptor = Local(descriptor);
        let (mut present, mut list, mut defaulted) = (0, null_mut(), 0);
        // SAFETY: the descriptor is alive, and Windows fills in the rest.
        ok(unsafe { GetSecurityDescriptorDacl(descriptor.0, &mut present, &mut list, &mut defaulted) })?;
        reads_already(list, sid(OWN)?.0, sid(ALL)?.0)
    }

    /// The rules that are written are read through the handle that writes them, so they are asked once more.
    #[test]
    fn what_is_enough_by_the_time_it_could_be_written_stays_as_it_is() {
        let place =
            std::env::current_exe().unwrap().with_file_name(format!("fast-sandbox-rules-{}", std::process::id()));
        // A folder whose rules are these and no others.
        let folder = |name: &str, rules: &[&str]| {
            let path = place.join(name);
            std::fs::create_dir_all(&path).unwrap();
            let mut command = std::process::Command::new("icacls");
            command.arg(&path).args(["/inheritance:r", "/grant", "*S-1-1-0:(OI)(CI)F"]).args(rules);
            assert!(command.status().unwrap().success());
            path
        };
        let lacking = folder("lacking", &[]);
        let enough = folder("enough", &[&format!("*{ALL}:(OI)(CI)(RX)")]);
        let open = |path: &Path, access| {
            let file = std::fs::OpenOptions::new()
                .access_mode(access)
                .custom_flags(FILE_FLAG_BACKUP_SEMANTICS)
                .open(path)
                .unwrap();
            OwnedHandle::from(file)
        };
        // SAFETY: a list that Windows has given us.
        let count = |path| unsafe { (*Rules::of(&open(path, READ_CONTROL)).unwrap().list).AceCount };
        let before = count(&enough);
        // Another folder stands in for one whose rules another program has changed in the meantime.
        let asked = std::cell::Cell::new(0);
        let own = sid(OWN).unwrap();
        // Never dropped: what `own` points to is not freed the way a container is.
        let container = std::mem::ManuallyDrop::new(Container(own.0));
        let result = container.may_read(
            |access| {
                asked.set(asked.get() + 1);
                Ok(open(if access & WRITE_DAC == 0 { &lacking } else { &enough }, access))
            },
            true,
        );
        assert!(result.is_ok(), "{result:?}");
        assert_eq!(asked.get(), 3);
        assert_eq!(count(&enough), before);
        std::fs::remove_dir_all(place).unwrap();
    }

    /// Another program writes over the rules right after they were written.
    #[test]
    fn rules_that_are_written_over_are_written_once_more() {
        let run = |kept_from: u32| {
            let (mut written, mut looks) = (Vec::new(), 0);
            let result = widen_until_kept(
                0,
                |rules: &u32| {
                    written.push(*rules);
                    Ok(())
                },
                || {
                    looks += 1;
                    Ok((looks, looks >= kept_from))
                },
            );
            (result, written)
        };
        assert_eq!(run(1), (Ok(()), vec![0]));
        // The second time from what is there by then.
        assert_eq!(run(2), (Ok(()), vec![0, 1]));
        assert_eq!(run(3), (Err(ERROR_BUSY), vec![0, 1]));
    }

    /// Entries from further up can let the container read while a refusal there makes its own entry needed.
    #[test]
    fn only_an_own_entry_counts_as_kept() {
        let inherited = format!("(D;OICIID;FR;;;{ALL})(A;OICIID;FRFX;;;{ALL})");
        let own = format!("(A;OICI;FRFX;;;{OWN}){inherited}");
        let kept = |rules: &str| {
            let text: Vec<u16> = format!("D:{rules}").encode_utf16().chain([0]).collect();
            let mut descriptor = null_mut();
            // SAFETY: the text ends with a zero, and Windows fills in the pointer.
            ok(unsafe {
                ConvertStringSecurityDescriptorToSecurityDescriptorW(
                    text.as_ptr(),
                    SDDL_REVISION_1,
                    &mut descriptor,
                    null_mut(),
                )
            })?;
            let descriptor = Local(descriptor);
            let (mut present, mut list, mut defaulted) = (0, null_mut(), 0);
            // SAFETY: the descriptor is alive, and Windows fills in the rest.
            ok(unsafe { GetSecurityDescriptorDacl(descriptor.0, &mut present, &mut list, &mut defaulted) })?;
            Rules { list, _descriptor: descriptor }.kept(sid(OWN)?.0, sid(ALL)?.0)
        };
        assert_eq!(kept(&inherited), Ok(false));
        assert_eq!(kept(&own), Ok(true));
        // What is seen after each write decides: written over once, it is written again, and twice is too often.
        let run = |seen: [&str; 2]| {
            let mut looks = seen.iter();
            widen_until_kept((), |()| Ok(()), || Ok(((), kept(looks.next().copied().unwrap_or_default())?)))
        };
        assert_eq!(run([&inherited, &own]), Ok(()));
        assert_eq!(run([&inherited, &inherited]), Err(ERROR_BUSY));
    }

    #[test]
    fn a_folder_without_a_list_of_rules_is_refused_and_left_as_it_is() {
        let path = std::env::current_exe().unwrap().with_file_name(format!("fast-sandbox-open-{}", std::process::id()));
        std::fs::create_dir_all(&path).unwrap();
        let open = |access| {
            let file = std::fs::OpenOptions::new()
                .access_mode(access)
                .custom_flags(FILE_FLAG_BACKUP_SEMANTICS)
                .open(&path)
                .unwrap();
            OwnedHandle::from(file)
        };
        let folder = open(READ_CONTROL | WRITE_DAC);
        // SAFETY: the handle is open; no list, and none from further up.
        done(unsafe {
            SetSecurityInfo(
                raw(&folder),
                SE_FILE_OBJECT,
                DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION,
                null_mut(),
                null_mut(),
                null(),
                null(),
            )
        })
        .unwrap();
        assert!(Rules::of(&folder).unwrap().list.is_null());
        drop(folder);
        let own = sid(OWN).unwrap();
        // Never dropped, as above.
        let container = std::mem::ManuallyDrop::new(Container(own.0));
        for strict in [true, false] {
            let result = container.may_read(|access| Ok(open(access)), strict);
            assert!(matches!(result, Err(Refused::Failed(ERROR_INVALID_ACL))), "{strict}: {result:?}");
        }
        assert!(Rules::of(&open(READ_CONTROL)).unwrap().list.is_null());
        std::fs::remove_dir_all(&path).unwrap();
    }

    #[test]
    fn the_folder_and_what_is_in_it_both_count() {
        for who in [OWN, ALL] {
            // In one rule, or as Windows writes it for the folders of programs.
            assert_eq!(ask(&format!("(A;OICI;FRFX;;;{who})")), Ok(true));
            assert_eq!(ask(&format!("(A;;FRFX;;;{who})(A;OICIIO;GRGX;;;{who})")), Ok(true));
            assert_eq!(ask(&format!("(A;;FRFX;;;{who})(A;OIIO;GRGX;;;{who})(A;CIIO;GRGX;;;{who})")), Ok(true));
            for part in [
                format!("(A;;FRFX;;;{who})"),
                format!("(A;OICIIO;GRGX;;;{who})"),
                format!("(A;;FRFX;;;{who})(A;OIIO;GRGX;;;{who})"),
                format!("(A;;FRFX;;;{who})(A;CIIO;GRGX;;;{who})"),
                format!("(A;OICINP;FRFX;;;{who})"),
                format!("(A;OICI;FR;;;{who})"),
            ] {
                assert_eq!(ask(&part), Ok(false), "{part}");
            }
            // Full control, as Windows or a person may write it.
            for full in ["GA", "FA"] {
                assert_eq!(ask(&format!("(A;OICI;{full};;;{who})")), Ok(true), "{full}");
            }
        }
        assert_eq!(ask("(A;OICI;FRFX;;;WD)"), Ok(false));
    }

    #[test]
    fn a_refusal_is_not_passed_over() {
        let both = format!("(A;OICI;FRFX;;;{OWN})(A;OICI;FRFX;;;{ALL})");
        // Set here, it cannot be overruled; from further up, it can.
        assert_eq!(ask(&format!("(D;;FR;;;{ALL}){both}")), Err(ERROR_ACCESS_DENIED));
        assert_eq!(ask(&format!("(D;OICI;GA;;;{ALL}){both}")), Err(ERROR_ACCESS_DENIED));
        assert_eq!(ask(&format!("{both}(D;ID;FR;;;{ALL})")), Ok(false));
        // Also one that is only for what is inside: granting the right would not take it away.
        assert_eq!(ask(&format!("(D;OICIIO;GR;;;{ALL}){both}")), Err(ERROR_ACCESS_DENIED));
        assert_eq!(ask(&format!("{both}(D;OICIIOID;GR;;;{ALL})")), Ok(false));
        // Beside one from further up the entry itself is there, which is what is looked for after writing it.
        assert_eq!(parts(&format!("{both}(D;ID;FR;;;{ALL})")), Ok((true, true)));
        assert_eq!(ask(&format!("(D;;FR;;;{OWN}){both}")), Err(ERROR_ACCESS_DENIED));
        assert_eq!(ask(&format!("(D;;FR;;;WD){both}")), Ok(true));
    }
}
