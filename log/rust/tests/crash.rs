//! Real crashes, of this very program started once more.
use std::path::{Path, PathBuf};
use std::process::Command;

const HOW: &str = "FAST_LOG_TEST_CRASH";

/// What the second program does. It is a test only because the harness starts nothing else.
#[test]
fn crash_as_told() {
    let Some(how) = std::env::var_os(HOW) else { return };
    assert!(fast_log::start(Path::new(&std::env::var_os("FAST_LOG_TEST_FOLDER").unwrap()), "9.8.7"));
    fast_log::catch_crashes();
    match how.to_str().unwrap() {
        "panic" => panic!("the password is sesame"),
        // The harness does not see a panic of another thread, so this says how it ended.
        "thread" => {
            if std::thread::spawn(|| panic!("the password is sesame")).join().is_err() {
                std::process::exit(101);
            }
        }
        "kill" => std::process::abort(),
        #[cfg(windows)]
        "fault" => {
            // SAFETY: none; this is the point.
            unsafe { std::ptr::without_provenance_mut::<u8>(8).write_volatile(1) }
        }
        #[cfg(windows)]
        "overflow" => println!("{}", endless(1)),
        "error" => {
            fast_log::error("Save", &std::io::Error::other("the password is sesame"));
            fast_log::end();
        }
        other => unreachable!("{other}"),
    }
    std::process::exit(0);
}

#[cfg(windows)]
#[allow(unconditional_recursion)]
fn endless(depth: u64) -> u64 {
    let room = std::hint::black_box([depth; 64]);
    endless(depth + 1) + room[(depth % 64) as usize]
}

fn run(folder: &Path, how: &str) -> String {
    let done = Command::new(std::env::current_exe().unwrap())
        .args(["--exact", "crash_as_told", "--nocapture"])
        .env(HOW, how)
        .env("FAST_LOG_TEST_FOLDER", folder)
        .output()
        .unwrap();
    // Only the run that notes an error ends as it should.
    assert_eq!(done.status.success(), how == "error", "{how}: {}", done.status);
    let text = std::fs::read_to_string(folder.join("Logs/errors.log")).unwrap();
    assert!(!text.contains("sesame"), "{text}");
    text
}

fn folder(name: &str) -> PathBuf {
    let folder = Path::new(env!("CARGO_TARGET_TMPDIR")).join(format!("fast-log-{name}-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&folder);
    folder
}

#[test]
fn a_panic_leaves_its_place_but_not_its_words() {
    for how in ["panic", "thread"] {
        let text = run(&folder(how), how);
        assert_eq!(text.lines().count(), 1, "{text}");
        assert!(text.contains(" version=9.8.7 kind=crash stage=Panic at=crash.rs:"), "{text}");
        assert_eq!(text.contains(" frames="), cfg!(windows), "{text}");
        println!("{text}");
    }
}

#[test]
fn a_run_that_just_stops_is_noted_by_the_next() {
    let folder = folder("kill");
    assert_eq!(run(&folder, "kill"), "");
    let text = run(&folder, "error");
    let lines: Vec<_> = text.lines().collect();
    assert_eq!(lines.len(), 2, "{text}");
    assert!(lines[0].contains(" kind=interrupted previousStart=20"), "{text}");
    assert!(lines[1].contains(" kind=error stage=Save at=crash.rs:"), "{text}");
    assert!(lines[1].ends_with(" cause=Other"), "{text}");
    // That one ended as it should.
    assert_eq!(run(&folder, "error").matches("interrupted").count(), 1);
}

#[cfg(windows)]
#[test]
fn errors_outside_rust_leave_their_code_and_place() {
    for (how, code) in [("fault", "0xC0000005"), ("overflow", "0xC00000FD")] {
        let text = run(&folder(how), how);
        println!("{text}");
        let first = text.lines().next().unwrap_or_default();
        assert!(first.contains(&format!(" kind=crash stage=Fault code={code} frames=")), "{text}");
        // After an overflow there is no room to look at the calls.
        assert_eq!(text.contains(" stage=FaultCalls frames="), how == "fault", "{text}");
    }
}
