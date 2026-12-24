#![cfg(windows)]
use std::path::PathBuf;
use std::process::{Command, Stdio};
use std::time::{Duration, Instant};

use fast_protocol::{ask, capabilities_of, start_with, Action, Code, Failed, FileRef, Files, Find, Program, Request};

/// The example next to this test program.
fn peer() -> PathBuf {
    let tests = std::env::current_exe().unwrap();
    tests.parent().unwrap().parent().unwrap().join(r"examples\peer.exe")
}

fn request(path: &str) -> Request {
    Request { id: "r1".into(), action: Action::Word(Files { files: vec![FileRef::new(path)] }) }
}

#[test]
fn a_program_is_started_once_and_then_asked() {
    let request = request(r"C:\報告\一.pdf");
    assert!(matches!(ask(Program::FastVault, &peer(), &request), Err(Failed::NotRunning)));
    // The answer is complete while the program goes on.
    let start = Instant::now();
    let answer = start_with(&peer(), &request).unwrap();
    assert!(start.elapsed() < Duration::from_secs(5), "{:?}", start.elapsed());
    assert_eq!((answer.code, &answer.result["way"]), (Code::TAKEN, &"start".into()));
    assert_eq!(ask(Program::FastVault, &peer(), &request).unwrap().result["way"], "pipe");
    // Started again although it is open: the second process passes the request on.
    assert_eq!(start_with(&peer(), &request).unwrap().result["way"], "pipe");
    // What it does not offer is refused in the same way.
    let find = Request { id: "r2".into(), action: Action::Find(Find { text: None, folder: None }) };
    assert_eq!(start_with(&peer(), &find).unwrap().code, Code::ACTION);
}

#[test]
fn bad_starts() {
    assert_eq!(capabilities_of(Program::FastVault, &peer()), Some(vec!["word".to_owned()]));
    assert_eq!(capabilities_of(Program::FastPdf, &peer()), None);
    let relative = PathBuf::from("peer.exe");
    assert!(matches!(start_with(&relative, &request(r"C:\a.pdf")), Err(Failed::NotSent(_))));
    // Nothing is sent when the receiver would refuse it anyway.
    assert!(matches!(start_with(&peer(), &request(r"..\a.pdf")), Err(Failed::Invalid(Code::PATH))));
    // Standard input must be a pipe.
    let status = Command::new(peer()).arg("--request").stdin(Stdio::null()).stdout(Stdio::piped()).status().unwrap();
    assert_eq!(status.code(), Some(2));
}
