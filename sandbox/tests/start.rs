#![cfg(windows)]
use std::fs::File;
use std::hash::{BuildHasher, RandomState};
use std::io::{Read, Seek, Write};
use std::mem::ManuallyDrop;
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::path::{Path, PathBuf};
use std::sync::mpsc;
use std::time::{Duration, Instant};

use fast_sandbox::{forget, start, Child, Kind, Launch, Step};
use windows_sys::Win32::Foundation::{
    GetLastError, SetHandleInformation, ERROR_ALREADY_EXISTS, ERROR_WRITE_PROTECT, HANDLE_FLAG_INHERIT,
};
use windows_sys::Win32::Security::Authorization::{
    ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1,
};
use windows_sys::Win32::Security::SECURITY_ATTRIBUTES;
use windows_sys::Win32::Storage::FileSystem::GetLogicalDrives;
use windows_sys::Win32::System::JobObjects::CreateJobObjectW;
use windows_sys::Win32::System::Threading::{CreateMutexW, ReleaseMutex};

const MEMORY: usize = 64 << 20;
const PATIENCE: Duration = Duration::from_secs(20);

/// Removes what Windows has made for a container, also when the test fails. Declared before the programs that run in it,
/// so that it comes after them.
struct Forgotten(&'static str);

impl Drop for Forgotten {
    fn drop(&mut self) {
        _ = forget(self.0);
    }
}

/// Removes a link, never what it leads to, also when the test fails.
struct Link(PathBuf);

impl Drop for Link {
    fn drop(&mut self) {
        _ = std::fs::remove_dir(&self.0);
    }
}

/// The tests that open folders take turns: one of them keeps the others out of every folder for a while.
fn one_folder_test() -> std::sync::MutexGuard<'static, ()> {
    static FOLDERS: std::sync::Mutex<()> = std::sync::Mutex::new(());
    FOLDERS.lock().unwrap_or_else(std::sync::PoisonError::into_inner)
}

/// The example next to this test program.
fn child() -> PathBuf {
    let tests = std::env::current_exe().unwrap();
    let child = tests.parent().unwrap().parent().unwrap().join(r"examples\child.exe");
    assert!(child.is_file(), "{}", child.display());
    child
}

/// The output up to its end. Reading a pipe has no limit in time, so it is done aside: a test that hangs fails.
fn read_all(output: &File) -> Vec<u8> {
    let mut output = output.try_clone().unwrap();
    let (done, answer) = mpsc::channel();
    std::thread::spawn(move || {
        let mut all = Vec::new();
        let read = output.read_to_end(&mut all);
        _ = done.send(read.map(|_| all));
    });
    answer.recv_timeout(PATIENCE).expect("the output does not end").unwrap()
}

/// Each test has a container of its own, because they run at the same time.
fn launch(container: &str, kind: Kind) -> Child {
    launch_with(container, kind, MEMORY)
}

fn launch_with(container: &str, kind: Kind, memory: usize) -> Child {
    let program = child();
    let begin = Instant::now();
    let child = start(&Launch { program: &program, container, kind, memory, folder: None });
    println!("{kind:?} started in {:?}", begin.elapsed());
    child.unwrap_or_else(|e| panic!("{kind:?}: {e}"))
}

/// Gives the order and the rest of the input, and returns the exit code and the output.
fn run(container: &str, kind: Kind, input: &[u8]) -> (u32, Vec<u8>) {
    finish(launch(container, kind), input)
}

fn finish(mut child: Child, input: &[u8]) -> (u32, Vec<u8>) {
    let mut pipe = child.input.take().unwrap();
    let input = input.to_owned();
    let sending = std::thread::spawn(move || _ = pipe.write_all(&input));
    let output = read_all(&child.output);
    sending.join().unwrap();
    (child.wait(PATIENCE).unwrap().expect("still running"), output)
}

#[test]
fn more_than_the_pipes_hold_goes_both_ways() {
    let _forgotten = Forgotten("Fast.Test.Echo");
    // Not the same byte all along, so that parts out of order are noticed.
    let data: Vec<u8> = (0..5 << 20).map(|i: u32| (i % 251) as u8).collect();
    for kind in [Kind::Strict, Kind::Ordinary] {
        let (code, output) = run("Fast.Test.Echo", kind, &[b"echo\n", data.as_slice()].concat());
        // Not assert_eq, which would print all of it.
        assert!(code == 0 && output == data, "{kind:?}: {code:#X}, {} bytes", output.len());
    }
}

#[test]
fn memory_is_limited() {
    let _forgotten = Forgotten("Fast.Test.Memory");
    // The same request both times: what differs is the limit alone.
    const ORDER: &[u8] = b"memory\n96\n";
    for kind in [Kind::Strict, Kind::Ordinary] {
        let under = |memory| finish(launch_with("Fast.Test.Memory", kind, memory), ORDER);
        assert_eq!(under(256 << 20), (0, b"96".to_vec()), "{kind:?}");
        let (code, output) = under(MEMORY);
        assert!(code != 0 && output.is_empty(), "{kind:?}: {code:#X}");
    }
}

#[test]
fn dropping_ends_it() {
    let _forgotten = Forgotten("Fast.Test.Drop");
    let mut child = launch("Fast.Test.Drop", Kind::Ordinary);
    child.input.as_mut().unwrap().write_all(b"sleep\n").unwrap();
    assert_eq!(child.wait(Duration::from_millis(300)).unwrap(), None);
    // The other end of the pipe closes only when the program is gone.
    let output = child.output.try_clone().unwrap();
    drop(child);
    assert!(read_all(&output).is_empty());
}

#[test]
fn it_does_not_get_the_variables_of_the_user() {
    let _forgotten = Forgotten("Fast.Test.Environment");
    for kind in [Kind::Strict, Kind::Ordinary] {
        let (code, output) = run("Fast.Test.Environment", kind, b"environment\n");
        let output = String::from_utf8(output).unwrap();
        assert_eq!(code, 0, "{kind:?}");
        // Names only, here and below: the logs of the tests are public, and a value that got through may name the user.
        let mut names: Vec<&str> = output.lines().map(|l| l.split_once('=').map_or("?", |(name, _)| name)).collect();
        names.sort_unstable_by_key(|name| name.to_ascii_uppercase());
        println!("{kind:?}: {names:?}");
        assert_eq!(names, ["LOCALAPPDATA", "PATH", "SystemRoot", "TEMP", "TMP", "windir"]);
        // Windows puts the folder of the container in place of what was given.
        assert!(output.to_ascii_lowercase().contains(r"\packages\fast.test.environment\ac"), "{kind:?}");
    }
}

/// Only the two pipes are handed over, not whatever else the caller has marked to be inherited.
#[test]
fn it_does_not_inherit_other_handles() {
    let _forgotten = Forgotten("Fast.Test.Inherit");
    // Long and new each time, so that nothing else the program may find under the same number passes for it.
    let secret: String = (0..4).map(|i| format!("{:016x}", RandomState::new().hash_one(i))).collect();
    let path = child().with_file_name(format!("inherit-{}.txt", std::process::id()));
    std::fs::write(&path, &secret).unwrap();
    let mut file = File::open(&path).unwrap();
    let handle = file.as_raw_handle();
    // SAFETY: the handle is open.
    let marked = unsafe { SetHandleInformation(handle, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT) };
    assert_ne!(marked, 0);

    // The number does lead to the content where the handle is.
    // SAFETY: open, and left open: `file` closes it.
    let same = ManuallyDrop::new(unsafe { File::from_raw_handle(handle) });
    let mut read = String::new();
    (&*same).read_to_string(&mut read).unwrap();
    assert_eq!(read, secret);

    for kind in [Kind::Strict, Kind::Ordinary] {
        // A handle that is inherited shares the position in the file.
        file.rewind().unwrap();
        let order = format!("peek\n{}\n", handle as usize);
        let (code, output) = run("Fast.Test.Inherit", kind, order.as_bytes());
        let output = String::from_utf8_lossy(&output);
        println!("{kind:?}: {code:#X}");
        assert!(output.starts_with("reading\n"), "{kind:?}: {code:#X} {output}");
        assert!(!output.contains(&secret), "{kind:?}");
    }
    drop(file);
    std::fs::remove_file(&path).unwrap();
}

#[test]
fn one_at_a_time_and_nothing_is_left_for_the_next() {
    const NAME: &str = "Fast.Test.Left";
    let _forgotten = Forgotten(NAME);
    let program = child();
    let mut first = launch(NAME, Kind::Strict);
    let second =
        start(&Launch { program: &program, container: NAME, kind: Kind::Strict, memory: MEMORY, folder: None });
    let failure = second.err().unwrap();
    assert_eq!((failure.step, failure.code), (Step::Job, 170)); // ERROR_BUSY

    let folder = std::env::var("LOCALAPPDATA").unwrap() + r"\Packages\fast.test.left\AC";
    assert!(Path::new(&folder).is_dir());
    let file = Path::new(&folder).join("left.txt");
    first.input.take().unwrap().write_all(format!("leave\n{}\n", file.display()).as_bytes()).unwrap();
    assert_eq!(first.wait(PATIENCE).unwrap(), Some(0));
    assert!(file.is_file());
    drop(first);

    let look = format!("look\n{}\n", file.display());
    assert_eq!(run(NAME, Kind::Strict, look.as_bytes()), (0, b"nothing".to_vec()));
    assert!(!file.exists());
    forget(NAME).unwrap();
    assert!(!Path::new(&folder).exists());
}

/// The job holds for all sessions of the user, whatever the case of the name.
#[test]
fn a_name_is_taken_however_it_is_written_and_from_wherever() {
    let _forgotten = Forgotten("Fast.Test.Case");
    let program = child();
    let second = |container| {
        let launch = Launch { program: &program, container, kind: Kind::Ordinary, memory: MEMORY, folder: None };
        start(&launch).err().map(|e| (e.step, e.code))
    };
    let first = launch("Fast.Test.Case", Kind::Ordinary);
    assert_eq!(second("fast.test.CASE"), Some((Step::Job, 170))); // ERROR_BUSY
    drop(first);

    // As a program of this user in another session would hold it.
    let held = named_job(&format!(r"Global\Fast.Sandbox.{}.fast.test.held", user()));
    assert_eq!(second("Fast.Test.Held"), Some((Step::Job, 170)));
    drop(held);
}

/// The identity of the user that runs the tests.
fn user() -> String {
    let output = std::process::Command::new("whoami").args(["/user", "/fo", "csv", "/nh"]).output().unwrap();
    let line = String::from_utf8_lossy(&output.stdout).into_owned();
    line.trim().rsplit(',').next().unwrap().trim_matches('"').to_owned()
}

fn named_job(name: &str) -> OwnedHandle {
    let name: Vec<u16> = name.encode_utf16().chain([0]).collect();
    // SAFETY: the name ends with a zero.
    let job = unsafe { CreateJobObjectW(std::ptr::null(), name.as_ptr()) };
    assert!(!job.is_null());
    // SAFETY: just made for us.
    unsafe { OwnedHandle::from_raw_handle(job) }
}

#[test]
fn wrong_requests_say_where() {
    let _forgotten = Forgotten("Fast.Test.Wrong");
    fn ask(program: &Path, container: &str, memory: usize, folder: Option<&Path>) -> Option<Step> {
        start(&Launch { program, container, kind: Kind::Ordinary, memory, folder }).err().map(|e| e.step)
    }
    let step = |program: &Path, memory| ask(program, "Fast.Test.Wrong", memory, None);
    assert_eq!(step(Path::new("child.exe"), MEMORY), Some(Step::Arguments));
    assert_eq!(step(&child(), 0), Some(Step::Arguments));
    assert_eq!(step(&child().with_file_name("missing.exe"), MEMORY), Some(Step::Create));
    for name in ["", r"Fast\Test", "Fast.Test.名", &"n".repeat(65), ".", "..", "Fast.Test ", "Fast.Test.", "-Test"] {
        assert_eq!(ask(&child(), name, MEMORY, None), Some(Step::Arguments), "{name}");
        assert_eq!(forget(name).err().map(|e| e.step), Some(Step::Arguments), "{name}");
    }

    // Only a folder of its own is opened to the container.
    let place = std::env::temp_dir().join(format!("fast-sandbox-link-{}", std::process::id()));
    let (target, link) = (place.join("target"), place.join("link"));
    std::fs::create_dir_all(&target).unwrap();
    let _link = Link(link.clone());
    let linked = std::process::Command::new("cmd").args(["/c", "mklink", "/J"]).arg(&link).arg(&target).status();
    assert!(linked.unwrap().success());
    std::fs::create_dir_all(target.join("inner")).unwrap();
    let written = |end: &str| PathBuf::from(format!("{}{end}", target.display()));
    let roots =
        [r"C:\", r"C:", r"C:\.", r"C:\ ", r"C:\ .", r"C:\. ", r"C:\...", "C:/ ", r"\\?\C:\", r"\\?\C:\.", r"\\?\C:\ "];
    let others = [r"C:\Windows\..", r"C:\::$INDEX_ALLOCATION"].map(PathBuf::from);
    // Windows would take each of these for the folder that is there.
    let trimmed = [".", " ", r".\inner"].map(written);
    let folders = roots.map(PathBuf::from).into_iter().chain(others).chain(trimmed);
    for folder in folders.chain([link.clone(), place.join("missing"), child()]) {
        let answer = ask(&child(), "Fast.Test.Wrong", MEMORY, Some(&folder));
        assert_eq!(answer, Some(Step::Arguments), "{:?}", folder.display());
    }

    // Nothing from the network, however it is written. This needs the share of the drive that Windows has for
    // administrators, a free letter for a drive and the right to make links, which the automatic checks have.
    let share = r"\\localhost\c$";
    let status =
        |arguments: &[&str]| std::process::Command::new("cmd").arg("/c").args(arguments).status().unwrap().success();
    // SAFETY: only returns a number.
    let used = unsafe { GetLogicalDrives() };
    let free = (b'D'..=b'Z').rev().find(|letter| used & (1 << (letter - b'A')) == 0);
    let far = place.join("far");
    let _far = Link(far.clone());
    let drive = free.map(|letter| format!("{}:", char::from(letter))).filter(|drive| {
        Path::new(share).is_dir()
            && status(&["mklink", "/D", far.to_str().unwrap(), share])
            && status(&["net", "use", drive, share])
    });
    if let Some(drive) = drive {
        let answers: Vec<_> = [
            format!(r"{share}\Windows"),
            r"\\?\UNC\localhost\c$\Windows".into(),
            r"\\.\UNC\localhost\c$\Windows".into(),
            format!(r"{drive}\Windows"),
            far.join("Windows").display().to_string(),
        ]
        .map(|folder| (ask(&child(), "Fast.Test.Wrong", MEMORY, Some(Path::new(&folder))), folder))
        .into();
        assert!(status(&["net", "use", &drive, "/delete", "/y"]));
        for (answer, folder) in answers {
            assert_eq!(answer, Some(Step::Arguments), "{folder}");
        }
    } else {
        assert!(std::env::var_os("CI").is_none(), "no drive can be made of {share}");
        // Written past the capture of the tests, so that it is seen when they pass.
        writeln!(std::io::stderr(), "SKIPPED: the paths of the network, as no drive can be made of {share}").unwrap();
    }
    std::fs::remove_dir_all(&place).unwrap();
}

/// What a reader may need, and what it cannot have: the libraries for windows need the system calls that are taken away.
#[test]
fn libraries_for_windows_do_not_load() {
    let _forgotten = Forgotten("Fast.Test.Load");
    const ORDER: &[u8] =
        b"load\nbcrypt.dll advapi32.dll dbghelp.dll setupapi.dll dxgi.dll gdi32.dll user32.dll ole32.dll shell32.dll\n";
    for kind in [Kind::Strict, Kind::Ordinary] {
        let (code, output) = run("Fast.Test.Load", kind, ORDER);
        let output = String::from_utf8(output).unwrap();
        println!("{kind:?}\n{output}");
        assert_eq!(code, 0);
        let loaded: Vec<(&str, bool)> =
            output.lines().map(|l| l.split_once(' ').unwrap()).map(|(name, code)| (name, code == "0")).collect();
        assert_eq!(
            loaded,
            [
                ("bcrypt.dll", true),
                ("advapi32.dll", true),
                ("dbghelp.dll", true),
                ("setupapi.dll", true),
                ("dxgi.dll", true),
                ("gdi32.dll", false),
                ("user32.dll", false),
                ("ole32.dll", false),
                ("shell32.dll", false),
            ],
            "{kind:?}"
        );
    }
}

#[test]
fn a_folder_can_be_opened_for_reading_only() {
    let _turn = one_folder_test();
    let _forgotten = Forgotten("Fast.Test.Folder");
    let folder = std::env::temp_dir().join(format!("fast-sandbox-{}", std::process::id()));
    std::fs::create_dir_all(folder.join("inner")).unwrap();
    let file = folder.join("inner").join("file.txt");
    std::fs::write(&file, "content").unwrap();
    let program = child();
    let ask = |kind, folder, order: String| {
        let launch = Launch { program: &program, container: "Fast.Test.Folder", kind, memory: MEMORY, folder };
        let mut child = start(&launch).unwrap_or_else(|e| panic!("{e}"));
        child.input.take().unwrap().write_all(order.as_bytes()).unwrap();
        let output = String::from_utf8(read_all(&child.output)).unwrap();
        (child.wait(PATIENCE).unwrap(), output)
    };
    let look = format!("look\n{}\n", file.display());
    for kind in [Kind::Strict, Kind::Ordinary] {
        assert_eq!(ask(kind, None, look.clone()), (Some(0), "nothing".into()));
    }
    for kind in [Kind::Strict, Kind::Ordinary, Kind::Strict] {
        assert_eq!(ask(kind, Some(&folder), look.clone()), (Some(0), "content".into()));
    }
    for kind in [Kind::Strict, Kind::Ordinary] {
        for name in ["new.txt", r"inner\file.txt"] {
            let order = format!("leave\n{}\n", folder.join(name).display());
            // ERROR_ACCESS_DENIED
            assert_eq!(ask(kind, Some(&folder), order), (Some(0), "5".into()), "{kind:?} {name}");
        }
    }
    assert!(!folder.join("new.txt").exists());
    assert_eq!(std::fs::read_to_string(&file).unwrap(), "content");

    // While another one is changing the rules of a folder, a start that has nothing to change goes ahead. One that has
    // waits, and then gives up. The holder is a thread of its own, because the one that holds a mutex gets it again. The
    // other tests that open folders wait for this one.
    let fresh = folder.with_extension("fresh");
    std::fs::create_dir_all(&fresh).unwrap();
    let turn: Vec<u16> = format!(r"Global\Fast.Sandbox.Folder.{}", user()).encode_utf16().chain([0]).collect();
    let refused = |folder| {
        let launch = Launch {
            program: &program,
            container: "Fast.Test.Folder",
            kind: Kind::Strict,
            memory: MEMORY,
            folder: Some(folder),
        };
        start(&launch).err().map(|e| (e.step, e.code))
    };
    let (taken, when_taken) = mpsc::channel();
    let (release, when_released) = mpsc::channel::<()>();
    let name = turn.clone();
    let holder = std::thread::spawn(move || {
        // SAFETY: the name ends with a zero, and the new mutex belongs to this thread.
        let mutex = unsafe { CreateMutexW(std::ptr::null(), 1, name.as_ptr()) };
        // SAFETY: only reads a value of this thread.
        let error = unsafe { GetLastError() };
        assert!(!mutex.is_null());
        // SAFETY: just made for us.
        let _mutex = unsafe { OwnedHandle::from_raw_handle(mutex) };
        // One that was there already would not belong to this thread.
        assert_ne!(error, ERROR_ALREADY_EXISTS);
        taken.send(()).unwrap();
        _ = when_released.recv_timeout(PATIENCE);
        // SAFETY: owned by this thread.
        unsafe { ReleaseMutex(mutex) };
    });
    when_taken.recv_timeout(PATIENCE).unwrap();
    let granted = ask(Kind::Strict, Some(&folder), look.clone());
    let waited = refused(&fresh);
    release.send(()).unwrap();
    holder.join().unwrap();
    assert_eq!(granted, (Some(0), "content".into()));
    assert_eq!(waited, Some((Step::Folder, 170))); // ERROR_BUSY

    // As a program with more rights would leave it: nobody else may open it.
    let closed = closed_mutex(&turn);
    assert_eq!(refused(&fresh), Some((Step::Folder, 170))); // ERROR_BUSY
    drop(closed);
    std::fs::remove_dir_all(&fresh).unwrap();
    std::fs::remove_dir_all(&folder).unwrap();
}

/// FAT32 and exFAT keep no rules, so no right can be given there. A strict container reads nothing and is refused a
/// folder; an ordinary one reads what lies there without any right. FAST_SANDBOX_FAT names a folder on such a drive; the
/// program lies there too, as that of a tool on a removable drive does.
#[test]
fn a_program_on_a_fat_drive_gets_a_folder_only_in_an_ordinary_container() {
    let _turn = one_folder_test();
    let Some(place) = std::env::var_os("FAST_SANDBOX_FAT") else {
        // Written past the capture of the tests, so that it is seen when they pass.
        writeln!(std::io::stderr(), "SKIPPED: FAST_SANDBOX_FAT names no folder on a FAT drive").unwrap();
        return;
    };
    let _forgotten = Forgotten("Fast.Test.Fat");
    let folder = PathBuf::from(place).join(format!("fast-sandbox-{}", std::process::id()));
    std::fs::create_dir_all(&folder).unwrap();
    let (program, file) = (folder.join("child.exe"), folder.join("file.txt"));
    std::fs::copy(child(), &program).unwrap();
    std::fs::write(&file, "content").unwrap();
    let order = format!("look\n{}\n", file.display());
    // All of them first, so that one run tells about each.
    let mut seen = Vec::new();
    for kind in [Kind::Strict, Kind::Ordinary] {
        for given in [None, Some(folder.as_path())] {
            let launch = Launch { program: &program, container: "Fast.Test.Fat", kind, memory: MEMORY, folder: given };
            let result = match start(&launch) {
                Ok(child) => {
                    let (code, output) = finish(child, order.as_bytes());
                    format!("ran, {code}, {}", String::from_utf8_lossy(&output))
                }
                Err(e) => format!("{:?}, {}", e.step, e.code),
            };
            seen.push(format!("{kind:?}, folder {}: {result}", given.is_some()));
        }
    }
    assert_eq!(
        seen,
        [
            "Strict, folder false: ran, 0, nothing",
            "Strict, folder true: Folder, 50",
            "Ordinary, folder false: ran, 0, content",
            "Ordinary, folder true: ran, 0, content",
        ]
    );
    std::fs::remove_dir_all(&folder).unwrap();
}

/// The right cannot be written there, and the reason is not taken for a wrong request. FAST_SANDBOX_READONLY names a
/// folder on a drive with rules that is protected against writing and has not given the right before.
#[test]
fn a_folder_on_a_drive_that_cannot_be_written_says_so() {
    let _turn = one_folder_test();
    let Some(folder) = std::env::var_os("FAST_SANDBOX_READONLY").map(PathBuf::from) else {
        // Written past the capture of the tests, so that it is seen when they pass.
        writeln!(std::io::stderr(), "SKIPPED: FAST_SANDBOX_READONLY names no folder").unwrap();
        return;
    };
    let _forgotten = Forgotten("Fast.Test.ReadOnly");
    let program = child();
    let launch = Launch {
        program: &program,
        container: "Fast.Test.ReadOnly",
        kind: Kind::Strict,
        memory: MEMORY,
        folder: Some(&folder),
    };
    let failure = start(&launch).err().expect("started");
    println!("{failure}");
    assert_eq!((failure.step, failure.code), (Step::Folder, ERROR_WRITE_PROTECT));
}

fn closed_mutex(name: &[u16]) -> OwnedHandle {
    let rules: Vec<u16> = "D:P".encode_utf16().chain([0]).collect();
    let mut attributes = SECURITY_ATTRIBUTES {
        nLength: size_of::<SECURITY_ATTRIBUTES>() as u32,
        lpSecurityDescriptor: std::ptr::null_mut(),
        bInheritHandle: 0,
    };
    // SAFETY: the text ends with a zero, and Windows fills in the pointer. It is not freed: the test ends soon.
    let made = unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            rules.as_ptr(),
            SDDL_REVISION_1,
            &mut attributes.lpSecurityDescriptor,
            std::ptr::null_mut(),
        )
    };
    assert_ne!(made, 0);
    // SAFETY: the name ends with a zero, and the attributes are alive.
    let mutex = unsafe { CreateMutexW(&raw const attributes, 0, name.as_ptr()) };
    // SAFETY: only reads a value of this thread.
    let error = unsafe { GetLastError() };
    assert!(!mutex.is_null());
    // One that was there already would keep its own rules.
    assert_ne!(error, ERROR_ALREADY_EXISTS);
    // SAFETY: just made for us.
    unsafe { OwnedHandle::from_raw_handle(mutex) }
}
