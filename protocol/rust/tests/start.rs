#![cfg(windows)]
use std::io::{Read, Write};
use std::path::PathBuf;
use std::process::{Child, Command, ExitStatus, Stdio};
use std::time::{Duration, Instant};

use fast_protocol::{ask, capabilities_of, start_with, Action, Code, Failed, FileRef, Files, Find, Program, Request};

/// The example next to this test program. `cargo test` of the whole package builds it first. With `--test start` alone
/// it may be missing or an old one: build it then with `cargo build --example peer` in the same profile.
fn peer() -> PathBuf {
    let tests = std::env::current_exe().unwrap();
    tests.parent().unwrap().parent().unwrap().join(r"examples\peer.exe")
}

fn request(path: &str) -> Request {
    Request { id: "r1".into(), action: Action::Word(Files { files: vec![FileRef::new(path)] }) }
}

/// A started program, ended when a test stops early.
struct Running(Child);

impl Drop for Running {
    fn drop(&mut self) {
        _ = self.0.kill();
        _ = self.0.wait();
    }
}

impl Running {
    /// How it ended, waited for no longer than `limit`.
    fn ended(&mut self, limit: Duration) -> ExitStatus {
        let start = Instant::now();
        loop {
            if let Some(status) = self.0.try_wait().unwrap() {
                return status;
            }
            assert!(start.elapsed() < limit, "it does not end");
            std::thread::sleep(Duration::from_millis(20));
        }
    }

    /// All that it prints until its output ends, waited for no longer than `limit`.
    fn printed(&mut self, limit: Duration) -> Vec<u8> {
        let mut output = self.0.stdout.take().unwrap();
        let (send, received) = std::sync::mpsc::channel();
        // Reading has no limit of its own. Ending the program, as dropping it does, ends it too.
        std::thread::spawn(move || {
            let mut printed = Vec::new();
            output.read_to_end(&mut printed).unwrap();
            _ = send.send(printed);
        });
        received.recv_timeout(limit).expect("its output does not end")
    }
}

/// A copy of the program, removed also when an assertion fails.
struct Removed(PathBuf);

impl Drop for Removed {
    fn drop(&mut self) {
        // It may still be ending.
        let start = Instant::now();
        while std::fs::remove_file(&self.0).is_err() && self.0.exists() && start.elapsed() < Duration::from_secs(2) {
            std::thread::sleep(Duration::from_millis(20));
        }
    }
}

/// The program that has become the window, for which there is no handle here. It ends on the request "end".
struct Window;

impl Drop for Window {
    fn drop(&mut self) {
        _ = ask(Program::FastVault, &peer(), &ending());
    }
}

fn lock_is_not_taken_while_another_one_runs() {
    // A name of its own, so that no other test counts.
    let copy = Removed(peer().with_file_name(format!("locking-{}.exe", std::process::id())));
    std::fs::copy(peer(), &copy.0).unwrap();
    let locking = Request { id: "l1".into(), action: Action::Lock {} };
    {
        // It has no pipe, as one raised by User Account Control has none.
        let _other = Running(Command::new(&copy.0).arg("--wait").stdin(Stdio::piped()).spawn().unwrap());
        assert_eq!(start_with(&copy.0, &locking).unwrap().code, Code::BUSY);
    }
    // The one that has answered may still be ending.
    let start = Instant::now();
    while start_with(&copy.0, &locking).unwrap().code != Code::TAKEN {
        assert!(start.elapsed() < Duration::from_secs(10), "alone, it does not lock");
        std::thread::sleep(Duration::from_millis(200));
    }
}

/// The JSON of an answer that was printed with its length in front, and nothing else.
fn answer_in(printed: &[u8]) -> serde_json::Value {
    let (length, text) = printed.split_first_chunk::<4>().unwrap();
    assert_eq!(u32::from_le_bytes(*length) as usize, text.len());
    serde_json::from_slice(text).unwrap()
}

/// The program keeps the two handles that it was given: after the answer its output goes on until it ends.
fn the_output_ends_only_with_the_program() {
    let mut command = Command::new(peer());
    command.arg("--request").env("FAST_PEER_KEPT", "1");
    let mut child = Running(command.stdin(Stdio::piped()).stdout(Stdio::piped()).spawn().unwrap());
    let _window = Window;
    child.0.stdin.take().unwrap().write_all(&request(r"C:\a.pdf").to_text().unwrap()).unwrap();
    let mut output = child.0.stdout.take().unwrap();
    let (send, received) = std::sync::mpsc::channel();
    std::thread::spawn(move || {
        let mut length = [0; 4];
        output.read_exact(&mut length).unwrap();
        let mut answer = vec![0; u32::from_le_bytes(length) as usize];
        output.read_exact(&mut answer).unwrap();
        _ = send.send(answer);
        let mut rest = Vec::new();
        output.read_to_end(&mut rest).unwrap();
        _ = send.send(rest);
    });
    let answer: serde_json::Value =
        serde_json::from_slice(&received.recv_timeout(Duration::from_secs(15)).unwrap()).unwrap();
    // Both are pipes still.
    assert_eq!(answer["result"]["kept"], serde_json::json!([3, 3]));
    assert!(received.recv_timeout(Duration::from_secs(1)).is_err(), "its output has ended");
    assert!(child.0.try_wait().unwrap().is_none());
    assert_eq!(ask(Program::FastVault, &peer(), &ending()).unwrap().result["id"], "end");
    assert_eq!(received.recv_timeout(Duration::from_secs(10)).expect("its output does not end"), b"");
    assert_eq!(child.ended(Duration::from_secs(10)).code(), Some(0));
}

/// Copies of the program that write their answers themselves.
fn only_a_whole_answer_with_its_length_counts() {
    for (how, counts) in [("whole", true), ("more", true), ("long", false), ("cut", false), ("plain", false)] {
        let copy = Removed(peer().with_file_name(format!("says-{how}-{}.exe", std::process::id())));
        std::fs::copy(peer(), &copy.0).unwrap();
        let start = Instant::now();
        let result = start_with(&copy.0, &request(r"C:\a.pdf"));
        // Neither waits for a program that goes on.
        assert!(start.elapsed() < Duration::from_secs(10), "{how}: {:?}", start.elapsed());
        match result {
            Ok(answer) => assert!(counts && answer.code == Code::TAKEN, "{how}: {answer:?}"),
            Err(failed) => assert!(!counts && matches!(failed, Failed::NoAnswer), "{how}: {failed:?}"),
        }
    }
}

fn ending() -> Request {
    Request { id: "end".into(), ..request(r"C:\a.pdf") }
}

/// Starts the program with an answer larger than the pipe holds and never reads it. It becomes the window all the
/// same, and ends by itself.
fn an_answer_that_is_not_read_does_not_keep_the_program() {
    let files = vec![FileRef::new(r"C:\a.pdf"); 101];
    let big = Request { id: "big".into(), action: Action::Word(Files { files }) };
    let start = Instant::now();
    let mut command = Command::new(peer());
    let mut child = Running(command.arg("--request").stdin(Stdio::piped()).stdout(Stdio::piped()).spawn().unwrap());
    child.0.stdin.take().unwrap().write_all(&big.to_text().unwrap()).unwrap();
    // The pipe answers just before the program begins to write its answer. Asking through the pipe does not read what
    // the program printed, so that pipe stays full.
    let poll = Request { id: "poll".into(), ..request(r"C:\a.pdf") };
    while ask(Program::FastVault, &peer(), &poll).is_err() {
        assert!(start.elapsed() < Duration::from_secs(30), "its pipe does not answer");
        std::thread::sleep(Duration::from_millis(50));
    }
    // "end" comes while the program still writes. It waits for it only once the answer is written or given up, and ends
    // 2 s later.
    let since_end = Instant::now();
    assert_eq!(ask(Program::FastVault, &peer(), &ending()).unwrap().result["way"], "pipe");
    // Had the answer got out, the program would have ended by now: so it did meet a pipe that was full.
    std::thread::sleep(Duration::from_secs(4).saturating_sub(since_end.elapsed()));
    assert!(child.0.try_wait().unwrap().is_none(), "it has not waited for its answer to be read");
    // Writing may take 5 s and the end 2 s more: should writing be allowed much longer, this fails.
    assert_eq!(child.ended(Duration::from_secs(10).saturating_sub(since_end.elapsed())).code(), Some(0));
    // Not all of the answer got out. It may be nothing: when Windows calls off a write to a pipe that is not yet done,
    // it takes back all of it.
    let printed = child.printed(Duration::from_secs(10));
    assert!(printed.len() < 200_000, "{}", printed.len());
}

#[test]
fn a_program_is_started_once_and_then_asked() {
    // Here, because only one test at a time can have the program as the window: a pipe of another program file would
    // keep `lock` from being taken.
    lock_is_not_taken_while_another_one_runs();
    an_answer_that_is_not_read_does_not_keep_the_program();
    the_output_ends_only_with_the_program();
    let request = request(r"C:\報告\一.pdf");
    let under = |id: &str| Request { id: id.into(), ..request.clone() };
    assert!(matches!(ask(Program::FastVault, &peer(), &request), Err(Failed::NotRunning)));
    // The answer is complete while the program goes on.
    let _window = Window;
    let start = Instant::now();
    let answer = start_with(&peer(), &under("start-1")).unwrap();
    assert!(start.elapsed() < Duration::from_secs(5), "{:?}", start.elapsed());
    assert_eq!((answer.code, &answer.result["way"]), (Code::TAKEN, &"start".into()));
    assert_eq!(answer.result["id"], "start-1");
    // What did not come through the pipe has no caller that is known.
    assert!(!answer.result.contains_key("caller"));
    // The second process waits for `status` no longer than any caller does; the open one answers after 3 s.
    let files = Files { files: vec![FileRef::new(r"C:\a.txt")] };
    let status = Request { id: "r3".into(), action: Action::Status(files) };
    let result = start_with(&peer(), &status);
    assert!(matches!(result, Err(Failed::NoAnswer)), "{result:?}");
    // A program that ended with nothing to say would look the same, so what the second process prints is looked at.
    let mut command = Command::new(peer());
    let mut child = Running(command.arg("--request").stdin(Stdio::piped()).stdout(Stdio::piped()).spawn().unwrap());
    child.0.stdin.take().unwrap().write_all(&status.to_text().unwrap()).unwrap();
    let printed = child.printed(Duration::from_secs(15));
    assert_eq!(child.ended(Duration::from_secs(10)).code(), Some(0));
    let printed = answer_in(&printed);
    assert_eq!((&printed["code"], &printed["request_id"]), (&9.into(), &"r3".into()));
    let answer = ask(Program::FastVault, &peer(), &under("pipe-2")).unwrap();
    assert_eq!((&answer.result["way"], &answer.result["id"]), (&"pipe".into(), &"pipe-2".into()));
    assert_eq!(answer.result["caller"], std::process::id());
    // Started again although it is open: the second process passes the request on.
    let answer = start_with(&peer(), &under("again-3")).unwrap();
    assert_eq!((&answer.result["way"], &answer.result["id"]), (&"pipe".into(), &"again-3".into()));
    // The caller then is the process that passed it on, not this one.
    assert_ne!(answer.result["caller"], std::process::id());
    // A copy does not take the open program for its own, so nothing is sent.
    // The number keeps a file that an earlier run has left, and that is still held, out of the way.
    let copy = peer().with_file_name(format!("peer-copy-{}.exe", std::process::id()));
    _ = std::fs::remove_file(&copy);
    let copy = Removed(copy);
    std::fs::copy(peer(), &copy.0).unwrap();
    assert_eq!(start_with(&copy.0, &under("copy-4")).unwrap().code, Code::BUSY);
    drop(copy);
    // What it does not offer is refused in the same way.
    let find = Request { id: "r2".into(), action: Action::Find(Find { text: None, folder: None }) };
    assert_eq!(start_with(&peer(), &find).unwrap().code, Code::ACTION);
    // It is gone before the test ends, so that a run or build right after does not meet it.
    assert_eq!(ask(Program::FastVault, &peer(), &ending()).unwrap().result["id"], "end");
    let start = Instant::now();
    while !matches!(ask(Program::FastVault, &peer(), &request), Err(Failed::NotRunning)) {
        assert!(start.elapsed() < Duration::from_secs(10), "it does not end");
        std::thread::sleep(Duration::from_millis(50));
    }
}

#[test]
fn input_that_does_not_end_is_given_up() {
    // The last one goes on sending a byte every half second: the time is for the whole request, not for each part.
    for (sent, trickled) in [(&b""[..], false), (br#"{"version":1,"request_id":"r1","#, false), (b"", true)] {
        let start = Instant::now();
        let mut command = Command::new(peer());
        let mut child = Running(command.arg("--request").stdin(Stdio::piped()).stdout(Stdio::piped()).spawn().unwrap());
        // Held open until the program has ended.
        let mut input = child.0.stdin.take().unwrap();
        input.write_all(sent).unwrap();
        let mut next = Duration::ZERO;
        let status = loop {
            if let Some(status) = child.0.try_wait().unwrap() {
                break status;
            }
            // The time counts from before the program starts, which may take long on a busy computer.
            assert!(start.elapsed() < Duration::from_secs(30), "it does not end");
            if trickled && start.elapsed() >= next {
                // It may have ended in the meantime.
                _ = input.write_all(b" ");
                next += Duration::from_millis(500);
            }
            std::thread::sleep(Duration::from_millis(20));
        };
        assert!(start.elapsed() > Duration::from_millis(4500), "{:?}", start.elapsed());
        let printed = child.printed(Duration::from_secs(10));
        assert_eq!((status.code(), printed), (Some(2), Vec::new()));
        drop(input);
    }
}

#[test]
fn bad_starts() {
    assert_eq!(capabilities_of(Program::FastVault, &peer()), Some(vec!["word".to_owned(), "status".to_owned()]));
    assert_eq!(capabilities_of(Program::FastPdf, &peer()), None);
    let relative = PathBuf::from("peer.exe");
    assert!(matches!(start_with(&relative, &request(r"C:\a.pdf")), Err(Failed::NotSent(_))));
    // Nothing is sent when the receiver would refuse it anyway.
    assert!(matches!(start_with(&peer(), &request(r"..\a.pdf")), Err(Failed::Invalid(Code::PATH))));
    only_a_whole_answer_with_its_length_counts();
    // Standard input must be a pipe.
    let mut command = Command::new(peer());
    let mut child = Running(command.arg("--request").stdin(Stdio::null()).stdout(Stdio::piped()).spawn().unwrap());
    assert_eq!(child.ended(Duration::from_secs(10)).code(), Some(2));
}
