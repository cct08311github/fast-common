#![cfg(windows)]
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

use fast_sandbox::{forget, start, Child, Kind, Launch, Step};
use windows_sys::Win32::System::Diagnostics::Debug::{GetErrorMode, SEM_NOOPENFILEERRORBOX};

const MEMORY: usize = 64 << 20;
const PATIENCE: Duration = Duration::from_secs(20);

/// The example next to this test program.
fn child() -> PathBuf {
    let tests = std::env::current_exe().unwrap();
    let child = tests.parent().unwrap().parent().unwrap().join(r"examples\child.exe");
    assert!(child.is_file(), "{}", child.display());
    child
}

/// Each test has a container of its own, because they run at the same time.
fn launch(container: &str, kind: Kind) -> Child {
    let program = child();
    let begin = Instant::now();
    let child = start(&Launch { program: &program, container, kind, memory: MEMORY, folder: None });
    println!("{kind:?} started in {:?}", begin.elapsed());
    child.unwrap_or_else(|e| panic!("{kind:?}: {e}"))
}

/// Gives the order and the rest of the input, and returns the exit code and the output.
fn run(container: &str, kind: Kind, input: &[u8]) -> (u32, Vec<u8>) {
    let mut child = launch(container, kind);
    let mut pipe = child.input.take().unwrap();
    let input = input.to_owned();
    let sending = std::thread::spawn(move || _ = pipe.write_all(&input));
    let mut output = Vec::new();
    child.output.read_to_end(&mut output).unwrap();
    sending.join().unwrap();
    (child.wait(PATIENCE).unwrap().expect("still running"), output)
}

#[test]
fn more_than_the_pipes_hold_goes_both_ways() {
    let data = vec![7; 5 << 20];
    for kind in [Kind::Strict, Kind::Ordinary] {
        let (code, output) = run("Fast.Test.Echo", kind, &[b"echo\n", data.as_slice()].concat());
        assert_eq!((code, output.len()), (0, data.len()), "{kind:?}");
    }
}

#[test]
fn memory_is_limited() {
    assert_ne!(run("Fast.Test.Memory", Kind::Ordinary, b"memory\n").0, 0);
}

#[test]
fn dropping_ends_it() {
    let mut child = launch("Fast.Test.Drop", Kind::Ordinary);
    child.input.as_mut().unwrap().write_all(b"sleep\n").unwrap();
    assert_eq!(child.wait(Duration::from_millis(300)).unwrap(), None);
    // The other end of the pipe closes only when the program is gone.
    let mut output = child.output.try_clone().unwrap();
    drop(child);
    assert_eq!(output.read(&mut [0]).unwrap(), 0);
}

#[test]
fn it_does_not_get_the_variables_of_the_user() {
    for kind in [Kind::Strict, Kind::Ordinary] {
        let output = String::from_utf8(run("Fast.Test.Environment", kind, b"environment\n").1).unwrap();
        println!("{output}");
        for name in ["USERNAME", "USERPROFILE", "COMPUTERNAME", "USERDOMAIN", "GITHUB_WORKSPACE"] {
            assert!(!output.lines().any(|l| l.starts_with(name)), "{output}");
        }
    }
}

/// The setting that keeps the messages of Windows away belongs to the whole program that starts others.
#[test]
fn starts_at_the_same_time_leave_the_setting_as_it_was() {
    // Other tests that start something change it for a moment as well, so this looks until it is back.
    let threads: Vec<_> = (0..8)
        .map(|i| {
            std::thread::spawn(move || {
                for _ in 0..5 {
                    drop(launch(&format!("Fast.Test.Together.{i}"), Kind::Strict));
                }
                forget(&format!("Fast.Test.Together.{i}")).unwrap();
            })
        })
        .collect();
    threads.into_iter().for_each(|t| t.join().unwrap());
    let begin = Instant::now();
    // SAFETY: a number only.
    while unsafe { GetErrorMode() } & SEM_NOOPENFILEERRORBOX != 0 {
        assert!(begin.elapsed() < PATIENCE);
        std::thread::sleep(Duration::from_millis(5));
    }
}

#[test]
fn one_at_a_time_and_nothing_is_left_for_the_next() {
    const NAME: &str = "Fast.Test.Left";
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

#[test]
fn wrong_requests_say_where() {
    let ask = |program: &Path, container: &str, memory, folder| {
        start(&Launch { program, container, kind: Kind::Ordinary, memory, folder }).err().map(|e| e.step)
    };
    let step = |program: &Path, memory| ask(program, "Fast.Test.Wrong", memory, None);
    assert_eq!(step(Path::new("child.exe"), MEMORY), Some(Step::Arguments));
    assert_eq!(step(&child(), 0), Some(Step::Arguments));
    assert_eq!(step(&child().with_file_name("missing.exe"), MEMORY), Some(Step::Create));
    for name in ["", r"Fast\Test", "Fast.Test.名", &"n".repeat(65)] {
        assert_eq!(ask(&child(), name, MEMORY, None), Some(Step::Arguments), "{name}");
        assert_eq!(forget(name).err().map(|e| e.step), Some(Step::Arguments), "{name}");
    }

    // Only a folder of its own is opened to the container.
    let place = std::env::temp_dir().join(format!("fast-sandbox-link-{}", std::process::id()));
    let (target, link) = (place.join("target"), place.join("link"));
    std::fs::create_dir_all(&target).unwrap();
    let linked = std::process::Command::new("cmd").args(["/c", "mklink", "/J"]).arg(&link).arg(&target).status();
    assert!(linked.unwrap().success());
    for folder in
        [Path::new(r"C:\"), Path::new(r"C:"), Path::new(r"C:\Windows\.."), &link, &place.join("missing"), &child()]
    {
        let answer = ask(&child(), "Fast.Test.Wrong", MEMORY, Some(folder));
        assert_eq!(answer, Some(Step::Arguments), "{}", folder.display());
    }
    std::fs::remove_dir_all(&place).unwrap();
}

/// What a reader may need, and what it cannot have: the libraries for windows need the system calls that are taken away.
#[test]
fn libraries_for_windows_do_not_load() {
    const ORDER: &[u8] =
        b"load\nbcrypt.dll advapi32.dll dbghelp.dll setupapi.dll dxgi.dll gdi32.dll user32.dll ole32.dll shell32.dll\n";
    for kind in [Kind::Strict, Kind::Ordinary] {
        let (code, output) = run("Fast.Test.Load", kind, ORDER);
        let output = String::from_utf8(output).unwrap();
        println!("{kind:?}\n{output}");
        assert_eq!(code, 0);
        assert!(output.contains("bcrypt.dll 0") && !output.contains("user32.dll 0"));
    }
}

#[test]
fn a_folder_can_be_opened_for_reading_only() {
    let folder = std::env::temp_dir().join(format!("fast-sandbox-{}", std::process::id()));
    std::fs::create_dir_all(folder.join("inner")).unwrap();
    let file = folder.join("inner").join("file.txt");
    std::fs::write(&file, "content").unwrap();
    let program = child();
    let ask = |kind, folder, order: String| {
        let launch = Launch { program: &program, container: "Fast.Test.Folder", kind, memory: MEMORY, folder };
        let mut child = start(&launch).unwrap_or_else(|e| panic!("{e}"));
        child.input.take().unwrap().write_all(order.as_bytes()).unwrap();
        let mut output = String::new();
        child.output.read_to_string(&mut output).unwrap();
        (child.wait(PATIENCE).unwrap(), output)
    };
    let look = format!("look\n{}\n", file.display());
    for kind in [Kind::Strict, Kind::Ordinary] {
        assert_eq!(ask(kind, None, look.clone()), (Some(0), "nothing".into()));
    }
    for kind in [Kind::Strict, Kind::Ordinary, Kind::Strict] {
        assert_eq!(ask(kind, Some(&folder), look.clone()), (Some(0), "content".into()));
    }
    let leave = |name| format!("leave\n{}\n", folder.join(name).display());
    assert_ne!(ask(Kind::Ordinary, Some(&folder), leave("new.txt")).0, Some(0));
    assert_ne!(ask(Kind::Ordinary, Some(&folder), leave(r"inner\file.txt")).0, Some(0));
    assert_eq!(std::fs::read_to_string(&file).unwrap(), "content");
    std::fs::remove_dir_all(&folder).unwrap();
}
