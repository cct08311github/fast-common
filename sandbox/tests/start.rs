#![cfg(windows)]
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::time::Duration;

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

fn launch(kind: Kind) -> Child {
    let program = child();
    let launch = Launch { program: &program, container: "Fast.Test.A", kind, memory: MEMORY };
    start(&launch).unwrap_or_else(|e| panic!("{kind:?}: {e}"))
}

/// Gives the order and the rest of the input, and returns the exit code and the output.
fn run(kind: Kind, input: &[u8]) -> (u32, Vec<u8>) {
    let mut child = launch(kind);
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
        let (code, output) = run(kind, &[b"echo\n", data.as_slice()].concat());
        assert_eq!((code, output.len()), (0, data.len()), "{kind:?}");
    }
}

#[test]
fn memory_is_limited() {
    assert_ne!(run(Kind::Ordinary, b"memory\n").0, 0);
}

#[test]
fn dropping_ends_it() {
    let mut child = launch(Kind::Ordinary);
    child.input.as_mut().unwrap().write_all(b"sleep\n").unwrap();
    assert_eq!(child.wait(Duration::from_millis(300)).unwrap(), None);
    // The other end of the pipe closes only when the program is gone.
    let mut output = child.output.try_clone().unwrap();
    drop(child);
    assert_eq!(output.read(&mut [0]).unwrap(), 0);
}

#[test]
fn it_learns_nothing_from_the_environment() {
    let output = String::from_utf8(run(Kind::Ordinary, b"environment\n").1).unwrap();
    println!("{output}");
    for name in ["USERNAME", "USERPROFILE", "COMPUTERNAME", "USERDOMAIN", "GITHUB_WORKSPACE"] {
        assert!(!output.lines().any(|l| l.starts_with(name)), "{output}");
    }
}

#[test]
fn a_container_can_be_forgotten() {
    let program = child();
    for _ in 0..2 {
        let launch = Launch { program: &program, container: "Fast.Test.Forgotten", kind: Kind::Strict, memory: MEMORY };
        let mut child = start(&launch).unwrap();
        drop(child.input.take());
        assert_eq!(child.wait(PATIENCE).unwrap(), Some(3));
        forget("Fast.Test.Forgotten").unwrap();
    }
}

#[test]
fn wrong_requests_say_where() {
    let step = |program: &Path, memory| {
        start(&Launch { program, container: "Fast.Test.A", kind: Kind::Ordinary, memory }).err().map(|e| e.step)
    };
    assert_eq!(step(Path::new("child.exe"), MEMORY), Some(Step::Arguments));
    assert_eq!(step(&child(), 0), Some(Step::Arguments));
    assert_eq!(step(&child().with_file_name("missing.exe"), MEMORY), Some(Step::Create));
}
