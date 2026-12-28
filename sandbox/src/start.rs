//! The one way to start a program with few rights.
use std::ffi::{c_void, OsStr, OsString};
use std::fs::File;
use std::io;
use std::mem::{size_of, size_of_val};
use std::os::windows::ffi::OsStringExt;
use std::os::windows::io::OwnedHandle;
use std::path::{Component, Path, PathBuf, Prefix};
use std::ptr::{null, null_mut};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::Duration;

use windows_sys::Win32::Foundation::{
    SetHandleInformation, ERROR_INVALID_PARAMETER, HANDLE, HANDLE_FLAG_INHERIT, WAIT_OBJECT_0, WAIT_TIMEOUT,
};
use windows_sys::Win32::Security::SECURITY_CAPABILITIES;
use windows_sys::Win32::Storage::FileSystem::GetDriveTypeW;
use windows_sys::Win32::System::Diagnostics::Debug::{
    GetErrorMode, SetErrorMode, SEM_FAILCRITICALERRORS, SEM_NOGPFAULTERRORBOX, SEM_NOOPENFILEERRORBOX,
    THREAD_ERROR_MODE,
};
use windows_sys::Win32::System::Pipes::CreatePipe;
use windows_sys::Win32::System::SystemInformation::GetSystemDirectoryW;
use windows_sys::Win32::System::Threading::{
    CreateProcessW, DeleteProcThreadAttributeList, GetExitCodeProcess, InitializeProcThreadAttributeList, ResumeThread,
    TerminateProcess, UpdateProcThreadAttribute, WaitForSingleObject, CREATE_SUSPENDED, CREATE_UNICODE_ENVIRONMENT,
    DETACHED_PROCESS, EXTENDED_STARTUPINFO_PRESENT, LPPROC_THREAD_ATTRIBUTE_LIST, PROCESS_INFORMATION,
    PROC_THREAD_ATTRIBUTE_ALL_APPLICATION_PACKAGES_POLICY, PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY,
    PROC_THREAD_ATTRIBUTE_HANDLE_LIST, PROC_THREAD_ATTRIBUTE_JOB_LIST, PROC_THREAD_ATTRIBUTE_MITIGATION_POLICY,
    PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES, STARTF_USESTDHANDLES, STARTUPINFOEXW,
};

use crate::limits::{self, Container};
use crate::win::{last, ok, owned, raw, wide, Code};

/// How little the container may reach.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    /// Not even what Windows opens to all containers.
    Strict,
    /// Also some system files and COM objects, and most of the user's settings in the registry, for reading only. Only for
    /// computers on which `Strict` does not work.
    Ordinary,
}

pub struct Launch<'a> {
    /// The full path of the program. It gets no arguments; what to do comes through its input.
    pub program: &'a Path,
    /// The name of the container, up to 64 letters, digits, dots, spaces, `-` and `_`, with a letter or digit at both
    /// ends. Names that differ only in case are the same one. One program at a time runs in it for each user; starting a
    /// second one fails with ERROR_BUSY.
    pub container: &'a str,
    pub kind: Kind,
    /// The most memory it may use, in bytes.
    pub memory: usize,
    /// The folder on this computer with the libraries and data that belong to it, which it may read with everything in
    /// it. The right stays with the folder and holds for all programs in a container of this name, so it must be one
    /// that holds nothing else. A whole drive, a link or a place on the network is refused, also one that is reached
    /// through a drive letter or through a link further up. So is a path with `..`, or with a part that ends with a dot
    /// or a space or holds a `:`.
    pub folder: Option<&'a Path>,
}

/// Where a start failed. The numbers are part of the interface for C#.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum Step {
    Arguments = 1,
    Container = 2,
    Job = 3,
    Pipes = 4,
    Attributes = 5,
    Create = 6,
    CheckJob = 7,
    CheckContainer = 8,
    CheckMitigations = 9,
    Resume = 10,
    Folder = 11,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Failure {
    pub step: Step,
    /// The error number of Windows.
    pub code: Code,
}

impl std::fmt::Display for Failure {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "{:?} failed: {}", self.step, io::Error::from_raw_os_error(self.code as i32))
    }
}

impl std::error::Error for Failure {}

trait At<T> {
    fn at(self, step: Step) -> Result<T, Failure>;
}

impl<T> At<T> for Result<T, Code> {
    fn at(self, step: Step) -> Result<T, Failure> {
        self.map_err(|code| Failure { step, code })
    }
}

/// A running program. Dropping it ends the program.
pub struct Child {
    /// Closing it tells the program that the input is complete.
    pub input: Option<File>,
    /// Another program that this one starts at the same moment, letting it inherit all handles, can hold this open longer
    /// than the program runs. So a limit in time is needed as well.
    pub output: File,
    pub(crate) process: OwnedHandle,
    pub(crate) job: OwnedHandle,
}

impl Child {
    /// The exit code, or None when the program still runs after that time.
    pub fn wait(&self, limit: Duration) -> io::Result<Option<u32>> {
        // The highest number means for ever.
        let limit = u32::try_from(limit.as_millis()).unwrap_or(u32::MAX).min(u32::MAX - 1);
        // SAFETY: the handle is open.
        match unsafe { WaitForSingleObject(raw(&self.process), limit) } {
            WAIT_OBJECT_0 => {
                let mut code = 0;
                // SAFETY: the handle is open.
                ok(unsafe { GetExitCodeProcess(raw(&self.process), &mut code) })
                    .map_err(|_| io::Error::last_os_error())?;
                Ok(Some(code))
            }
            WAIT_TIMEOUT => Ok(None),
            _ => Err(io::Error::last_os_error()),
        }
    }
}

const WRONG: Failure = Failure { step: Step::Arguments, code: ERROR_INVALID_PARAMETER };

/// The name becomes part of the name of the job as well, where a `\` has a meaning, and of a folder, where dots and spaces
/// at the ends have one.
fn container_name(name: &str) -> Option<Vec<u16>> {
    let allowed = |b: u8| b.is_ascii_alphanumeric() || b". -_".contains(&b);
    let ends = |b: Option<u8>| b.is_some_and(|b| b.is_ascii_alphanumeric());
    let fits =
        name.len() <= 64 && ends(name.bytes().next()) && ends(name.bytes().next_back()) && name.bytes().all(allowed);
    fits.then(|| wide(OsStr::new(name))).flatten()
}

/// Whether the path begins with the letter of a drive of this computer.
fn is_local(path: &Path) -> bool {
    const REMOTE: u32 = 4; // DRIVE_REMOTE
    let Some(Component::Prefix(prefix)) = path.components().next() else { return false };
    let (Prefix::Disk(letter) | Prefix::VerbatimDisk(letter)) = prefix.kind() else { return false };
    let root = [u16::from(letter), u16::from(b':'), u16::from(b'\\'), 0];
    // SAFETY: the name ends with a zero.
    unsafe { GetDriveTypeW(root.as_ptr()) != REMOTE }
}

/// The path of a folder of this computer that is not a drive, a share or a link, whose target would be opened instead.
/// With `..` it could be a drive as well. Windows drops dots and spaces at the ends of parts, and a `:` names a part of
/// what is there, so either could be another way to write a drive. The last question finds links further up that lead
/// away from this computer, or to a whole drive.
fn own_folder(folder: &Path) -> Option<PathBuf> {
    let odd = |part| match part {
        Component::CurDir | Component::ParentDir => true,
        Component::Normal(name) => {
            let name = name.as_encoded_bytes();
            name.ends_with(b".") || name.ends_with(b" ") || name.contains(&b':')
        }
        _ => false,
    };
    // First, so that nothing is asked of another computer.
    if !is_local(folder) || !folder.is_absolute() || folder.components().any(odd) {
        return None;
    }
    // What is checked here is also what gets the right. Put together again from its parts, without a separator at the
    // end: with one, Windows follows a link and the check would see its target.
    let full: PathBuf = std::path::absolute(folder).ok()?.components().collect();
    let own = full.parent().is_some()
        && full.symlink_metadata().is_ok_and(|m| m.is_dir())
        && full.canonicalize().is_ok_and(|real| is_local(&real) && real.parent().is_some());
    own.then_some(full)
}

/// Deletes the folder and the registry key that Windows has made for a container. For removing a tool; every start does
/// it by itself. No program may run in the container.
pub fn forget(container: &str) -> Result<(), Failure> {
    let name = container_name(container).ok_or(WRONG)?;
    Container::forget(&name).at(Step::Container)
}

pub fn start(launch: &Launch) -> Result<Child, Failure> {
    if !launch.program.is_absolute() || launch.memory == 0 {
        return Err(WRONG);
    }
    let program = wide(launch.program.as_os_str()).ok_or(WRONG)?;
    // The program reads its own path from here. A quotation mark cannot be part of a path.
    let mut command = wide(&quoted(launch.program.as_os_str())).ok_or(WRONG)?;
    let name = container_name(launch.container).ok_or(WRONG)?;

    let job = limits::job(launch.container, launch.memory).at(Step::Job)?;
    let container = Container::fresh(&name).at(Step::Container)?;
    if let Some(folder) = launch.folder {
        let folder = own_folder(folder).and_then(|full| wide(full.as_os_str())).ok_or(WRONG)?;
        container.may_read(&folder, launch.kind == Kind::Strict).at(Step::Folder)?;
    }
    let (child_input, input) = pipe().at(Step::Pipes)?;
    let (output, child_output) = pipe().at(Step::Pipes)?;
    let handed = [raw(&child_input), raw(&child_output)];
    for handle in handed {
        // SAFETY: the handle is open.
        ok(unsafe { SetHandleInformation(handle, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT) }).at(Step::Pipes)?;
    }
    let system = system_folder().at(Step::Arguments)?;
    let environment = environment(&system);
    let system = wide(&system).ok_or(WRONG)?;

    // Windows keeps pointers to all of these until the program is created.
    let capabilities = SECURITY_CAPABILITIES {
        AppContainerSid: container.sid(),
        Capabilities: null_mut(),
        CapabilityCount: 0,
        Reserved: 0,
    };
    let jobs = [raw(&job)];
    const NO_CHILDREN: u32 = 1; // PROCESS_CREATION_CHILD_PROCESS_RESTRICTED
    const OPT_OUT: u32 = 1; // PROCESS_CREATION_ALL_APPLICATION_PACKAGES_OPT_OUT
    let mut attributes = Attributes::with_room(6).at(Step::Attributes)?;
    attributes.set(PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES, &capabilities).at(Step::Attributes)?;
    attributes.set(PROC_THREAD_ATTRIBUTE_JOB_LIST, &jobs).at(Step::Attributes)?;
    attributes.set(PROC_THREAD_ATTRIBUTE_HANDLE_LIST, &handed).at(Step::Attributes)?;
    attributes.set(PROC_THREAD_ATTRIBUTE_MITIGATION_POLICY, &limits::MITIGATIONS).at(Step::Attributes)?;
    attributes.set(PROC_THREAD_ATTRIBUTE_CHILD_PROCESS_POLICY, &NO_CHILDREN).at(Step::Attributes)?;
    if launch.kind == Kind::Strict {
        attributes.set(PROC_THREAD_ATTRIBUTE_ALL_APPLICATION_PACKAGES_POLICY, &OPT_OUT).at(Step::Attributes)?;
    }

    // SAFETY: structures of numbers and pointers, for which zero means "not set".
    let (mut info, mut made): (STARTUPINFOEXW, PROCESS_INFORMATION) = unsafe { std::mem::zeroed() };
    info.StartupInfo.cb = size_of::<STARTUPINFOEXW>() as u32;
    info.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
    info.StartupInfo.hStdInput = handed[0];
    info.StartupInfo.hStdOutput = handed[1];
    info.lpAttributeList = attributes.list();
    let quiet = NoErrorWindows::new();
    // SAFETY: all texts end with a zero, and everything the attributes point to lives until after the call.
    let created = unsafe {
        CreateProcessW(
            program.as_ptr(),
            command.as_mut_ptr(),
            null(),
            null(),
            1,
            CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT | DETACHED_PROCESS | EXTENDED_STARTUPINFO_PRESENT,
            environment.as_ptr().cast(),
            system.as_ptr(),
            &raw const info.StartupInfo,
            &mut made,
        )
    };
    let created = ok(created);
    drop(quiet);
    created.at(Step::Create)?;
    // SAFETY: Windows has just given both handles to us.
    let (process, thread) = unsafe { (owned(made.hProcess), owned(made.hThread)) };
    // From here on, leaving early ends the program.
    let process = Suspended(process.at(Step::Create)?);
    let thread = thread.at(Step::Create)?;

    limits::check_job(&process.0, &job).at(Step::CheckJob)?;
    limits::check_container(&process.0, &container, launch.kind == Kind::Strict).at(Step::CheckContainer)?;
    limits::check_mitigations(&process.0).at(Step::CheckMitigations)?;

    // SAFETY: the handle is open.
    if unsafe { ResumeThread(raw(&thread)) } == u32::MAX {
        return Err(Failure { step: Step::Resume, code: last() });
    }
    Ok(Child { input: Some(File::from(input)), output: File::from(output), process: process.running(), job })
}

/// A program that cannot load its libraries ends with a code. Otherwise Windows shows a message, and until somebody has
/// closed it not even the job can end the program. New programs take this setting over from the one that starts them. It is
/// one for the whole program, so only one start at a time may change it.
struct NoErrorWindows {
    before: THREAD_ERROR_MODE,
    _turn: MutexGuard<'static, ()>,
}

impl NoErrorWindows {
    fn new() -> Self {
        static TURN: Mutex<()> = Mutex::new(());
        let turn = TURN.lock().unwrap_or_else(PoisonError::into_inner);
        // SAFETY: numbers only.
        let before = unsafe { GetErrorMode() };
        // SAFETY: as above.
        unsafe { SetErrorMode(before | SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX) };
        Self { before, _turn: turn }
    }
}

impl Drop for NoErrorWindows {
    fn drop(&mut self) {
        // SAFETY: a number only.
        unsafe { SetErrorMode(self.before) };
    }
}

/// Ends the program unless every check has passed. The job would do so too, but only if the program is in it.
struct Suspended(OwnedHandle);

impl Suspended {
    fn running(self) -> OwnedHandle {
        let this = std::mem::ManuallyDrop::new(self);
        // SAFETY: `this` is never dropped, so the handle has one owner.
        unsafe { std::ptr::read(&this.0) }
    }
}

impl Drop for Suspended {
    fn drop(&mut self) {
        // SAFETY: the handle is open.
        unsafe { TerminateProcess(raw(&self.0), 1) };
    }
}

/// The end to read from and the end to write to. Neither is inherited yet.
fn pipe() -> Result<(OwnedHandle, OwnedHandle), Code> {
    const ROOM: u32 = 64 * 1024;
    let (mut read, mut write): (HANDLE, HANDLE) = (null_mut(), null_mut());
    // SAFETY: Windows fills in both.
    ok(unsafe { CreatePipe(&mut read, &mut write, null(), ROOM) })?;
    // SAFETY: just made for us.
    unsafe { Ok((owned(read)?, owned(write)?)) }
}

fn quoted(path: &OsStr) -> OsString {
    let mut text = OsString::from("\"");
    text.push(path);
    text.push("\"");
    text
}

fn system_folder() -> Result<OsString, Code> {
    let mut buffer = [0u16; 260];
    // SAFETY: the size is that of the buffer.
    let length = unsafe { GetSystemDirectoryW(buffer.as_mut_ptr(), buffer.len() as u32) } as usize;
    if length == 0 || length >= buffer.len() {
        return Err(last());
    }
    Ok(OsString::from_wide(&buffer[..length]))
}

/// Only what Windows itself needs. The variables of the user stay out: they name the user, folders and servers. Windows
/// adds the paths of the container's own folder.
fn environment(system: &OsStr) -> Vec<u16> {
    let windows = Path::new(system).parent().map(Path::as_os_str).unwrap_or(system);
    let mut block = Vec::new();
    // Windows wants them in the order of the alphabet.
    for (name, value) in [
        ("LOCALAPPDATA=", system),
        ("PATH=", system),
        ("SystemRoot=", windows),
        ("TEMP=", system),
        ("TMP=", system),
        ("windir=", windows),
    ] {
        let mut entry = OsString::from(name);
        entry.push(value);
        block.extend(wide(&entry).unwrap_or_default());
    }
    block.push(0);
    block
}

/// The list of extra settings for a new program.
struct Attributes(Vec<usize>);

impl Attributes {
    fn with_room(count: u32) -> Result<Self, Code> {
        let mut size = 0;
        // SAFETY: with no list, Windows only says how much room it needs.
        unsafe { InitializeProcThreadAttributeList(null_mut(), count, 0, &mut size) };
        let mut room = vec![0usize; size.div_ceil(size_of::<usize>())];
        // SAFETY: the room has at least `size` bytes.
        ok(unsafe { InitializeProcThreadAttributeList(room.as_mut_ptr().cast(), count, 0, &mut size) })?;
        Ok(Self(room))
    }

    fn list(&mut self) -> LPPROC_THREAD_ATTRIBUTE_LIST {
        self.0.as_mut_ptr().cast()
    }

    /// `value` must live until the program is created: only a pointer to it is kept.
    fn set<T>(&mut self, kind: u32, value: &T) -> Result<(), Code> {
        let place = std::ptr::from_ref(value).cast::<c_void>();
        // SAFETY: the pointer and the size describe `value`.
        ok(unsafe {
            UpdateProcThreadAttribute(self.list(), 0, kind as usize, place, size_of_val(value), null_mut(), null())
        })
    }
}

impl Drop for Attributes {
    fn drop(&mut self) {
        // SAFETY: made in `with_room`.
        unsafe { DeleteProcThreadAttributeList(self.list()) };
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_a_drive_of_this_computer_is_local() {
        for path in [r"C:\Windows", r"\\?\C:\Windows"] {
            assert!(is_local(Path::new(path)), "{path}");
        }
        for path in [r"\\server\share\inner", r"\\?\UNC\server\share\inner", r"\\.\UNC\server\share\inner", "inner"] {
            assert!(!is_local(Path::new(path)), "{path}");
        }
    }

    /// Asked directly: a start that accepts a whole drive would change its rights.
    #[test]
    fn a_link_is_refused_also_with_a_separator_at_its_end() {
        let tests = std::env::current_exe().unwrap();
        let place = tests.with_file_name(format!("fast-sandbox-own-{}", std::process::id()));
        let folder = place.join("folder");
        std::fs::create_dir_all(&folder).unwrap();
        let (to_drive, to_folder) = (place.join("to-drive"), place.join("to-folder"));
        let drive = tests.ancestors().last().unwrap();
        for (link, target) in [(&to_drive, drive), (&to_folder, folder.as_path())] {
            let made = std::process::Command::new("cmd").args(["/c", "mklink", "/J"]).arg(link).arg(target).status();
            assert!(made.unwrap().success());
        }
        let ended = |path: &Path, end: &str| PathBuf::from(format!("{}{end}", path.display()));
        for link in [&to_drive, &to_folder] {
            for end in ["", r"\", "/", r"\\"] {
                let path = ended(link, end);
                assert_eq!(own_folder(&path), None, "{}", path.display());
            }
        }
        for end in ["", r"\"] {
            assert_eq!(own_folder(&ended(&folder, end)), Some(folder.clone()), "{end}");
        }
        // The links themselves, not what they lead to.
        for link in [to_drive, to_folder] {
            std::fs::remove_dir(link).unwrap();
        }
        std::fs::remove_dir_all(place).unwrap();
    }
}
