//! Real crashes, of this very program started once more.
use std::path::{Path, PathBuf};
use std::process::Command;

const HOW: &str = "FAST_LOG_TEST_CRASH";

/// What the second program does. It is a test only because the harness starts nothing else.
#[test]
fn crash_as_told() {
    let Some(how) = std::env::var_os(HOW) else { return };
    let folder = PathBuf::from(std::env::var_os("FAST_LOG_TEST_FOLDER").unwrap());
    if how == "together" {
        let started = std::time::Instant::now();
        while !folder.join("gate").exists() {
            assert!(started.elapsed().as_secs() < 60);
            std::thread::yield_now();
        }
    }
    assert!(fast_log::start(&folder, "9.8.7"));
    // Twice, as two parts of a program may: a crash is still noted once.
    fast_log::catch_crashes();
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
        // Starts together with others, once the gate is there.
        "together" => {
            for nth in 0..20 {
                fast_log::error("Draw", nth);
            }
            fast_log::end();
        }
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

fn again(folder: &Path, how: &str) -> Command {
    let mut command = Command::new(std::env::current_exe().unwrap());
    command.args(["--exact", "crash_as_told", "--nocapture"]).env(HOW, how).env("FAST_LOG_TEST_FOLDER", folder);
    command
}

fn run(folder: &Path, how: &str) -> String {
    let done = again(folder, how).output().unwrap();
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

/// Several programs that start at once with a file that is due to be put aside: nothing of it or of theirs is lost.
#[test]
fn programs_that_start_together_put_the_file_aside_at_most_once() {
    const PROGRAMS: usize = 8;
    let old = "an older line\n".repeat(10_000);
    for round in 0..10 {
        let folder = folder(&format!("together-{round}"));
        std::fs::create_dir_all(folder.join("Logs")).unwrap();
        std::fs::write(folder.join("Logs/errors.log"), &old).unwrap();
        let mut programs: Vec<_> = (0..PROGRAMS)
            .map(|_| again(&folder, "together").stdout(std::process::Stdio::null()).spawn().unwrap())
            .collect();
        std::fs::write(folder.join("gate"), "").unwrap();
        for program in &mut programs {
            assert!(program.wait().unwrap().success());
        }
        let read = |name: &str| std::fs::read_to_string(folder.join("Logs").join(name)).unwrap_or_default();
        let (now, previous) = (read("errors.log"), read("errors.previous.log"));
        // Put aside as a whole, or left because another program had it open.
        assert!(previous.starts_with(&old) || (previous.is_empty() && now.starts_with(&old)));
        let all = previous + &now;
        let new: Vec<_> = all.lines().filter(|line| !line.is_empty() && *line != "an older line").collect();
        assert_eq!(new.len(), PROGRAMS * 20, "{new:?}");
        assert!(new.iter().all(|line| line.contains(" kind=error stage=Draw ") && line.matches("kind=").count() == 1));
    }
}

/// A test build always unwinds, examples included, so this builds one of them once more, the way the tools are
/// built: in the release profile, in a folder of its own.
#[test]
fn a_panic_ends_a_release_program_even_where_it_is_caught() {
    let folder = folder("abort");
    let build = Path::new(env!("CARGO_TARGET_TMPDIR")).join("abort-build");
    let built = Command::new(env!("CARGO"))
        .args(["build", "--locked", "--release", "--example", "abort", "--manifest-path"])
        .arg(Path::new(env!("CARGO_MANIFEST_DIR")).join("Cargo.toml"))
        .arg("--target-dir")
        .arg(&build)
        .status()
        .unwrap();
    assert!(built.success());
    let program = build.join("release/examples/abort").with_extension(std::env::consts::EXE_EXTENSION);
    let done = Command::new(program).arg(&folder).output().unwrap();
    // The example leaves with 7 if the panic was caught.
    assert!(!done.status.success() && done.status.code() != Some(7), "{}", done.status);
    let text = std::fs::read_to_string(folder.join("Logs/errors.log")).unwrap();
    assert!(!text.contains("sesame"), "{text}");
    assert_eq!(text.lines().count(), 1, "{text}");
    assert!(text.contains(" kind=crash stage=Panic at=abort.rs:"), "{text}");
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
