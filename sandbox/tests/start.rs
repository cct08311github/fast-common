#![cfg(windows)]
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

use fast_sandbox::{forget, start, Child, Kind, Launch, Step};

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
    let child = start(&Launch { program: &program, container, kind, memory: MEMORY });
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
fn it_learns_nothing_from_the_environment() {
    let output = String::from_utf8(run("Fast.Test.Environment", Kind::Ordinary, b"environment\n").1).unwrap();
    println!("{output}");
    for name in ["USERNAME", "USERPROFILE", "COMPUTERNAME", "USERDOMAIN", "GITHUB_WORKSPACE"] {
        assert!(!output.lines().any(|l| l.starts_with(name)), "{output}");
    }
}

#[test]
fn one_at_a_time_and_nothing_is_left_for_the_next() {
    const NAME: &str = "Fast.Test.Left";
    let program = child();
    let mut first = launch(NAME, Kind::Strict);
    let second = start(&Launch { program: &program, container: NAME, kind: Kind::Strict, memory: MEMORY });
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
    let step = |program: &Path, memory| {
        start(&Launch { program, container: "Fast.Test.Wrong", kind: Kind::Ordinary, memory }).err().map(|e| e.step)
    };
    assert_eq!(step(Path::new("child.exe"), MEMORY), Some(Step::Arguments));
    assert_eq!(step(&child(), 0), Some(Step::Arguments));
    assert_eq!(step(&child().with_file_name("missing.exe"), MEMORY), Some(Step::Create));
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
