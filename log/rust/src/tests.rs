use super::*;
use std::path::PathBuf;
use std::sync::atomic::{AtomicU32, Ordering};

/// A folder of its own below the build folder, never one of the person.
fn folder() -> PathBuf {
    static NEXT: AtomicU32 = AtomicU32::new(0);
    let next = NEXT.fetch_add(1, Ordering::Relaxed);
    let tests = std::env::current_exe().unwrap().with_file_name("fast-log-tests");
    let folder = tests.join(format!("{}-{next}", std::process::id()));
    // An earlier run may have had the same number.
    let _ = fs::remove_dir_all(&folder);
    fs::create_dir_all(&folder).unwrap();
    folder
}

fn read(folder: &Path) -> Vec<String> {
    let text = fs::read_to_string(folder.join("Logs/errors.log")).unwrap();
    assert!(text.is_empty() || text.ends_with('\n'));
    // Without the time, which differs.
    text.lines()
        .map(|line| {
            assert!(Stamp::text_of(&line.as_bytes()[..24]).is_some(), "{line}");
            line[25..].to_owned()
        })
        .collect()
}

#[test]
fn errors_are_noted_by_stage_place_and_cause() {
    let folder = folder();
    let log = Log::open(&folder, "1.2.3").unwrap();
    log.error("Save", (&io::Error::from_raw_os_error(5)).into(), "crates/app/src/save.rs", 7);
    let secret = io::Error::new(io::ErrorKind::InvalidData, r"C:\secret\plan.docx is wrong");
    log.error("Open", (&secret).into(), "crates/app/src/open.rs", 8);
    log.error("Open", ().into(), "crates/app/src/open.rs", 9);
    log.crash(|line| line.word("stage", "Panic"));
    assert_eq!(
        read(&folder),
        [
            "version=1.2.3 kind=error stage=Save at=app/save.rs:7 code=0x00000005",
            "version=1.2.3 kind=error stage=Open at=app/open.rs:8 cause=InvalidData",
            "version=1.2.3 kind=error stage=Open at=app/open.rs:9",
            "version=1.2.3 kind=crash stage=Panic",
        ]
    );
}

#[test]
fn an_error_that_repeats_is_counted() {
    let folder = folder();
    let log = Log::open(&folder, "1").unwrap();
    for _ in 0..1234 {
        log.error("Draw", 1.into(), "a.rs", 1);
        log.error("Draw", 2.into(), "a.rs", 1);
    }
    let lines = read(&folder);
    assert_eq!(lines.len(), 8);
    assert!(lines[6].ends_with("at=a.rs:1 code=0x00000001 count=1000"), "{}", lines[6]);
}

#[test]
fn errors_beyond_those_counted_on_their_own_share_one_count() {
    let folder = folder();
    let log = Log::open(&folder, "1").unwrap();
    for code in 0..MOST_COUNTED as i32 {
        log.error("Draw", code.into(), "a.rs", 1);
    }
    // One new kind over and over, then many new ones once each: together they are 1000.
    for _ in 0..50 {
        log.error("Draw", 1000.into(), "a.rs", 1);
    }
    for code in 0..950 {
        log.error("Draw", (2000 + code).into(), "a.rs", 1);
    }
    // One that is counted on its own goes on as before.
    for _ in 0..9 {
        log.error("Draw", 0.into(), "a.rs", 1);
    }
    let lines = read(&folder);
    assert_eq!(lines.len(), MOST_COUNTED + 5, "{lines:?}");
    let shared = &lines[MOST_COUNTED..MOST_COUNTED + 4];
    assert!(shared.iter().all(|line| !line.contains("count=")), "{shared:?}");
    assert!(lines[MOST_COUNTED + 4].ends_with("code=0x00000000 count=10"), "{lines:?}");
}

#[test]
fn a_program_raised_through_uac_gets_no_log() {
    let folder = folder().join("tool");
    for answer in [Ok(true), Err(io::ErrorKind::PermissionDenied.into())] {
        assert!(Log::open_unless_raised(&folder, "1", || answer).is_err());
        assert!(!folder.exists());
    }
    assert!(Log::open_unless_raised(&folder, "1", || Ok(false)).is_ok());
}

#[test]
fn only_the_holder_of_the_mark_puts_the_file_aside() {
    let folder = folder();
    let aside = folder.join("Logs/errors.previous.log");
    let first = Log::open(&folder, "1").unwrap();
    fs::write(folder.join("Logs/errors.log"), vec![b'\n'; PUT_ASIDE as usize + 1]).unwrap();
    drop(Log::open(&folder, "1").unwrap());
    assert!(!aside.exists());
    first.end();
    drop(first);
    drop(Log::open(&folder, "1").unwrap());
    assert!(aside.exists());
}

#[test]
fn without_a_mark_that_opens_the_file_is_not_put_aside() {
    let folder = folder();
    fs::create_dir_all(folder.join("Logs/running")).unwrap();
    fs::write(folder.join("Logs/errors.log"), vec![b'\n'; PUT_ASIDE as usize + 1]).unwrap();
    let log = Log::open(&folder, "1").unwrap();
    log.error("Save", Cause::Unknown, "a.rs", 1);
    assert!(!folder.join("Logs/errors.previous.log").exists());
    assert!(fs::read_to_string(folder.join("Logs/errors.log")).unwrap().ends_with("stage=Save at=a.rs:1\n"));
}

/// The lines that both languages write alike, and those only Rust does (`../../cases/lines.txt`).
#[test]
fn lines_are_as_the_shared_sample_has_them() {
    let mut expected = include_str!("../../cases/lines.txt")
        .lines()
        .filter_map(|line| line.strip_prefix("both ").or_else(|| line.strip_prefix("rust ")));
    let folder = folder();
    drop(Log::open(&folder, "1.2.3").unwrap());
    let log = Log::open(&folder, "1.2.3").unwrap();
    for _ in 0..10 {
        log.error("Save", 5.into(), "crates/app/src/save.rs", 7);
    }
    log.error("Open", io::ErrorKind::InvalidData.into(), "crates/app/src/save.rs", 8);
    log.crash(|line| {
        line.word("stage", "Panic");
        line.place("crates/app/src/save.rs", 9);
        line.frames([0x1A2B3, 0x1A0F0]);
    });
    for _ in 0..1000 {
        for at in 0..MOST_COUNTED as u32 {
            log.error("Draw", 1.into(), "a.rs", at);
        }
    }
    let lines = read(&folder);
    let full = lines.last().unwrap();
    for line in lines.iter().take(5).chain([full]) {
        let mut wanted = expected.next().unwrap().replace("{file}", "app/save.rs");
        if let Some(before) = wanted.strip_suffix("{time}") {
            let time = line.strip_prefix(before).unwrap_or_else(|| panic!("{line}"));
            assert!(Stamp::text_of(time.as_bytes()).is_some(), "{line}");
            wanted = line.clone();
        }
        assert_eq!(*line, wanted);
    }
    assert_eq!(expected.next(), None);
}

#[test]
fn the_file_does_not_grow_without_end() {
    let folder = folder();
    for _ in 0..30 {
        let log = Log::open(&folder, "1").unwrap();
        for _ in 0..1000 {
            for at in 0..MOST_COUNTED as u32 {
                log.error("Draw", 1.into(), "a/rather/long/name/of/a/file/in/src/some/place/that_is_long.rs", at);
            }
        }
        log.crash(|line| line.word("stage", "Panic"));
        let lines = read(&folder);
        assert!(lines.ends_with(&["version=1 kind=full".to_owned(), "version=1 kind=crash stage=Panic".to_owned()]));
        log.end();
    }
    let size = |name: &str| fs::metadata(folder.join("Logs").join(name)).unwrap().len();
    let most = PUT_ASIDE + u64::from(MOST_ERRORS + 2) * Line::MOST as u64;
    assert!(size("errors.log") <= most);
    assert!(size("errors.previous.log") > PUT_ASIDE && size("errors.previous.log") <= most);
    assert_eq!(fs::read_dir(folder.join("Logs")).unwrap().count(), 3);
}

#[test]
fn a_file_that_stays_too_large_gets_no_more_errors() {
    for (size, full) in [(TOO_LARGE, false), (TOO_LARGE + 1, true)] {
        let folder = folder();
        let logs = folder.join("Logs");
        // Another program has it open, and a folder stands where it would be put aside: it stays on every system.
        let other = Log::open(&folder, "1").unwrap();
        fs::create_dir_all(logs.join("errors.previous.log/in-the-way")).unwrap();
        fs::OpenOptions::new().write(true).open(logs.join("errors.log")).unwrap().set_len(size).unwrap();
        let log = Log::open(&folder, "1").unwrap();
        for at in 0..3 {
            log.error("Draw", 1.into(), "a.rs", at);
        }
        log.crash(|line| line.word("stage", "Panic"));
        drop(other);
        let text = fs::read(logs.join("errors.log")).unwrap();
        // The zeros end no line, so one is ended first.
        let added = std::str::from_utf8(&text[size as usize..]).unwrap().strip_prefix('\n').unwrap();
        let added: Vec<_> = added.lines().map(|line| &line[25..]).collect();
        let kinds: Vec<_> = added.iter().map(|line| line.split(' ').nth(1).unwrap()).collect();
        let expected: &[&str] =
            if full { &["kind=full", "kind=crash"] } else { &["kind=error", "kind=error", "kind=error", "kind=crash"] };
        assert_eq!(kinds, expected);
    }
}

#[test]
fn a_run_without_an_end_is_noted_by_the_next() {
    let folder = folder();
    drop(Log::open(&folder, "1").unwrap());
    let second = Log::open(&folder, "1").unwrap();
    let lines = read(&folder);
    assert_eq!(lines.len(), 1);
    let before = lines[0].strip_prefix("version=1 kind=interrupted previousStart=").unwrap();
    // The digits of a time and its signs.
    assert!(before.starts_with("20") && before.ends_with('Z') && before.len() == 24, "{before}");

    // One that is still running is not taken for interrupted.
    let third = Log::open(&folder, "1").unwrap();
    assert_eq!(read(&folder).len(), 1);
    third.error("Save", ().into(), "a.rs", 1);
    drop(third);
    second.end();
    drop(second);
    drop(Log::open(&folder, "1").unwrap());
    assert_eq!(read(&folder).len(), 2);
}

#[test]
fn each_of_several_runs_without_an_end_is_noted() {
    let folder = folder();
    for version in ["1", "2", "3"] {
        drop(Log::open(&folder, version).unwrap());
    }
    let lines = read(&folder);
    assert_eq!(lines.len(), 2, "{lines:?}");
    for (line, version) in lines.iter().zip(["2", "3"]) {
        let before = line.strip_prefix(&format!("version={version} kind=interrupted previousStart=")).unwrap();
        assert!(before.starts_with("20") && before.ends_with('Z') && before.len() == 24, "{before}");
    }
}

#[test]
fn a_crash_that_was_noted_is_not_noted_as_interrupted() {
    let folder = folder();
    let log = Log::open(&folder, "1").unwrap();
    log.crash(|line| line.word("stage", "Panic"));
    drop(log);
    drop(Log::open(&folder, "1").unwrap());
    assert_eq!(read(&folder), ["version=1 kind=crash stage=Panic"]);
}

#[test]
fn words_put_into_the_mark_do_not_reach_the_log() {
    let folder = folder();
    fs::create_dir(folder.join("Logs")).unwrap();
    fs::write(folder.join("Logs/running"), "password\nsecond line").unwrap();
    drop(Log::open(&folder, "1").unwrap());
    assert_eq!(read(&folder), ["version=1 kind=interrupted previousStart=unknown"]);
}

#[test]
fn a_line_that_was_cut_off_is_ended_first() {
    for (before, kept) in [("half a line", "half a line\n"), ("a line\n", "a line\n"), ("", "")] {
        let folder = folder();
        fs::create_dir(folder.join("Logs")).unwrap();
        fs::write(folder.join("Logs/errors.log"), before).unwrap();
        let log = Log::open(&folder, "1").unwrap();
        log.error("Save", ().into(), "a.rs", 1);
        let text = fs::read_to_string(folder.join("Logs/errors.log")).unwrap();
        let added = text.strip_prefix(kept).unwrap();
        assert!(Stamp::text_of(&added.as_bytes()[..24]).is_some(), "{text:?}");
    }
}

/// Files that are links. The mark is left alone and the errors are still noted; a log that is a link means no log.
#[test]
fn files_that_are_links_are_not_written_through() {
    #[cfg(unix)]
    use std::os::unix::fs::symlink as link;
    #[cfg(windows)]
    use std::os::windows::fs::symlink_file as link;
    for name in ["errors.log", "running"] {
        let folder = folder();
        let elsewhere = folder.join("elsewhere");
        fs::write(&elsewhere, "as it was").unwrap();
        fs::create_dir(folder.join("Logs")).unwrap();
        if link(&elsewhere, folder.join("Logs").join(name)).is_err() {
            // Not every person of Windows may make one.
            assert!(cfg!(windows) && std::env::var_os("GITHUB_ACTIONS").is_none());
            return;
        }
        match Log::open(&folder, "1") {
            Ok(log) => {
                assert_eq!(name, "running");
                log.error("Save", ().into(), "a.rs", 1);
                log.end();
                assert_eq!(read(&folder).len(), 1);
            }
            Err(_) => assert_eq!(name, "errors.log"),
        }
        assert_eq!(fs::read_to_string(&elsewhere).unwrap(), "as it was");
    }
}

#[test]
fn many_threads_write_whole_lines() {
    let folder = folder();
    let log = Log::open(&folder, "1").unwrap();
    std::thread::scope(|scope| {
        for thread in 0..8 {
            let log = &log;
            scope.spawn(move || {
                // No more different errors than are counted on their own; crashes make up the rest.
                for at in 0..8 {
                    log.error("Draw", 1.into(), "a.rs", thread * 100 + at);
                }
                for _ in 0..13 {
                    log.crash(|line| line.word("stage", "Panic"));
                }
            });
        }
    });
    let lines = read(&folder);
    assert_eq!(lines.len(), 8 * 21);
    assert!(lines.iter().all(|line| line.starts_with("version=1 kind=") && line.matches("kind=").count() == 1));
}

#[test]
fn places_that_are_not_ours_are_refused() {
    assert!(Log::open(Path::new("relative"), "1").is_err());
    let folder = folder();
    fs::write(folder.join("Logs"), "a file").unwrap();
    assert!(Log::open(&folder, "1").is_err());
    fs::remove_file(folder.join("Logs")).unwrap();
    fs::create_dir_all(folder.join("Logs/errors.log")).unwrap();
    assert!(Log::open(&folder, "1").is_err());
    #[cfg(windows)]
    for wrong in [r"\\localhost\share\folder", r"\\?\UNC\localhost\share\folder", r"\\.\pipe\folder"] {
        assert!(Log::open(Path::new(wrong), "1").is_err());
    }
}

#[cfg(unix)]
#[test]
fn links_are_refused() {
    use std::os::unix::fs::symlink;
    let (folder, elsewhere) = (folder(), folder());
    symlink(&elsewhere, folder.join("Logs")).unwrap();
    assert!(Log::open(&folder, "1").is_err());
    fs::remove_file(folder.join("Logs")).unwrap();
    fs::create_dir(folder.join("Logs")).unwrap();
    fs::write(elsewhere.join("other"), "").unwrap();
    symlink(elsewhere.join("other"), folder.join("Logs/errors.log")).unwrap();
    assert!(Log::open(&folder, "1").is_err());
    assert_eq!(fs::metadata(elsewhere.join("other")).unwrap().len(), 0);
}

/// Junctions, because any user may make one.
#[cfg(windows)]
#[test]
fn links_are_refused() {
    let (folder, elsewhere) = (folder(), folder());
    let made = std::process::Command::new("cmd")
        .args(["/c", "mklink", "/J"])
        .arg(folder.join("Logs"))
        .arg(&elsewhere)
        .output()
        .unwrap();
    if !made.status.success() {
        // Not everywhere Windows programs run.
        assert!(std::env::var_os("GITHUB_ACTIONS").is_none());
        return;
    }
    assert!(Log::open(&folder, "1").is_err());
    assert_eq!(fs::read_dir(&elsewhere).unwrap().count(), 0);
}

#[cfg(windows)]
#[test]
fn a_file_that_another_program_writes_to_is_not_put_aside() {
    let folder = folder();
    let aside = folder.join("Logs/errors.previous.log");
    let mut first = Log::open(&folder, "1").unwrap();
    // Without the mark, so that the next one gets it and only the open file holds it back.
    first.running = None;
    (&first.file).write_all(&vec![b'\n'; PUT_ASIDE as usize + 1]).unwrap();
    drop(Log::open(&folder, "1").unwrap());
    assert!(!aside.exists());
    drop(first);
    drop(Log::open(&folder, "1").unwrap());
    assert!(aside.exists());
}

#[test]
fn only_a_file_held_alone_is_tried_again() {
    let mut tries = 0;
    let done = once_shared(|| {
        tries += 1;
        if tries < 3 {
            Err(io::Error::from_raw_os_error(32))
        } else {
            Ok(tries)
        }
    });
    assert_eq!(done.unwrap(), 3);
    // Not for ever, and not after another error.
    assert!(once_shared::<()>(|| Err(io::Error::from_raw_os_error(32))).is_err());
    let mut tries = 0;
    assert!(once_shared::<()>(|| {
        tries += 1;
        Err(io::Error::from_raw_os_error(5))
    })
    .is_err());
    assert_eq!(tries, 1);
}

#[cfg(windows)]
#[test]
fn a_file_held_alone_for_a_moment_still_gets_a_log() {
    use std::os::windows::fs::OpenOptionsExt;
    let folder = folder();
    fs::create_dir(folder.join("Logs")).unwrap();
    // A busy machine may let the file go later than the log waits, so it has several tries. Without the wait in the
    // log each of them fails.
    let log = (0..5).find_map(|_| {
        let alone = OpenOptions::new().append(true).create(true).share_mode(0).open(folder.join("Logs/errors.log"));
        let alone = alone.unwrap();
        let release = std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(30));
            drop(alone);
        });
        let log = Log::open(&folder, "1");
        release.join().unwrap();
        log.ok()
    });
    log.unwrap().error("Save", ().into(), "a.rs", 1);
    assert_eq!(read(&folder).len(), 1);
}
