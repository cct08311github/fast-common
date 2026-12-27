//! The pipe with callers and receivers that do not keep to the rules. Each test uses the name of another program, so
//! that they can run at the same time.
use std::fs::{File, OpenOptions};
use std::io::{Read, Write};
use std::os::windows::fs::OpenOptionsExt;
use std::path::PathBuf;
use std::ptr::null_mut;
use std::sync::Arc;
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::ERROR_ACCESS_DENIED;
use windows_sys::Win32::Security::{
    CreateWellKnownSid, DuplicateTokenEx, ImpersonateLoggedOnUser, SecurityImpersonation, SetTokenInformation,
    TokenIntegrityLevel, TokenPrimary, WinLowLabelSid, SID_AND_ATTRIBUTES, TOKEN_ALL_ACCESS, TOKEN_MANDATORY_LABEL,
};
use windows_sys::Win32::Storage::FileSystem::{SECURITY_ANONYMOUS, SECURITY_IDENTIFICATION, SECURITY_SQOS_PRESENT};
use windows_sys::Win32::System::SystemServices::SE_GROUP_INTEGRITY;
use windows_sys::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};

use super::channel::{Event, Until};
use super::identity::Identity;
use super::{ask, ok, owned, raw, Failed, Receiver, Server};
use crate::{Action, Answer, Code, FileRef, Files, Program, Request, MOST};

struct Echo;

impl Receiver for Echo {
    fn offers(&self, action: &str) -> bool {
        matches!(action, "word" | "status")
    }

    fn take(&self, request: Request, caller: u32) -> Answer {
        match request.action {
            Action::Word(files) => {
                let result = [
                    ("path".to_owned(), files.files[0].path.clone().into()),
                    ("id".to_owned(), request.id.into()),
                    ("caller".to_owned(), caller.into()),
                ];
                Answer::with(result.into_iter().collect())
            }
            _ => Code::BUSY.into(),
        }
    }
}

fn this_file() -> PathBuf {
    std::env::current_exe().unwrap()
}

fn request() -> Request {
    let files = vec![FileRef::new(r"C:\報告\一.pdf")];
    Request { id: "r1".into(), action: Action::Word(Files { files }) }
}

fn works(program: Program) {
    let answer = ask(program, &this_file(), &request()).unwrap();
    assert_eq!(answer.code, Code::TAKEN);
    assert_eq!(answer.result["path"], r"C:\報告\一.pdf");
    assert_eq!(answer.result["id"], "r1");
    assert_eq!(answer.result["caller"], std::process::id());
}

fn name(program: Program) -> String {
    Identity::of_this_program().unwrap().pipe(program)
}

/// A caller of our own making.
fn connect(name: &str, level: u32) -> std::io::Result<File> {
    OpenOptions::new().read(true).write(true).custom_flags(SECURITY_SQOS_PRESENT | level).open(name)
}

/// The same, with patience for a place that is just being freed.
fn connect_soon(name: &str) -> File {
    let start = Instant::now();
    loop {
        match connect(name, SECURITY_IDENTIFICATION) {
            Ok(pipe) => return pipe,
            Err(e) if start.elapsed() > Duration::from_secs(2) => panic!("{e}"),
            Err(_) => std::thread::sleep(Duration::from_millis(5)),
        }
    }
}

fn answer(mut pipe: File) -> Vec<u8> {
    let mut length = [0; 4];
    if pipe.read_exact(&mut length).is_err() {
        return Vec::new();
    }
    let mut text = vec![0; u32::from_le_bytes(length) as usize];
    pipe.read_exact(&mut text).unwrap();
    text
}

#[test]
fn a_request_arrives_and_is_answered() {
    let server = Server::start(Program::FastPdf, Arc::new(Echo)).unwrap();
    for _ in 0..20 {
        works(Program::FastPdf);
    }
    let threads: Vec<_> = (0..12).map(|_| std::thread::spawn(|| works(Program::FastPdf))).collect();
    threads.into_iter().for_each(|t| t.join().unwrap());

    let start = Instant::now();
    drop(server);
    assert!(start.elapsed() < Duration::from_secs(1));
    assert!(matches!(ask(Program::FastPdf, &this_file(), &request()), Err(Failed::NotRunning)));
}

#[test]
fn only_the_first_owner_of_a_name_receives() {
    let _server = Server::start(Program::FastEdit, Arc::new(Echo)).unwrap();
    assert!(Server::start(Program::FastEdit, Arc::new(Echo)).is_err());
    let other = PathBuf::from(r"C:\Windows\System32\notepad.exe");
    assert!(matches!(ask(Program::FastEdit, &other, &request()), Err(Failed::NotAllowed(_))));
    works(Program::FastEdit);
}

#[test]
fn bad_callers_harm_nobody_else() {
    let _server = Server::start(Program::FastFiles, Arc::new(Echo)).unwrap();
    let name = name(Program::FastFiles);

    // Cut off in the middle.
    let mut pipe = connect(&name, SECURITY_IDENTIFICATION).unwrap();
    pipe.write_all(&[100, 0, 0, 0, b'{']).unwrap();
    drop(pipe);
    // More than allowed.
    let mut pipe = connect_soon(&name);
    pipe.write_all(&u32::MAX.to_le_bytes()).unwrap();
    assert_eq!(Answer::read(&answer(pipe), "").unwrap().code, Code::TOO_LARGE);
    // Not a request.
    let mut pipe = connect_soon(&name);
    pipe.write_all(b"\x02\0\0\0{}").unwrap();
    assert_eq!(Answer::read(&answer(pipe), "").unwrap().code, Code::MALFORMED);
    // Does not say who it is.
    let text = request().to_text().unwrap();
    let mut pipe = connect(&name, SECURITY_ANONYMOUS).unwrap();
    pipe.write_all(&(text.len() as u32).to_le_bytes()).unwrap();
    pipe.write_all(&text).unwrap();
    assert_eq!(answer(pipe), b"");
    works(Program::FastFiles);

    // All places taken by callers that say nothing: they are sent away after five seconds.
    let silent: Vec<File> = (0..4).map(|_| connect_soon(&name)).collect();
    assert!(connect(&name, SECURITY_IDENTIFICATION).is_err());
    std::thread::sleep(Duration::from_millis(5500));
    works(Program::FastFiles);
    drop(silent);
}

#[test]
fn nobody_from_the_network_or_with_fewer_rights_gets_in() {
    let _server = Server::start(Program::FastHub, Arc::new(Echo)).unwrap();
    let name = name(Program::FastHub);
    let remote = name.replacen(r"\\.\", r"\\localhost\", 1);
    let error = connect(&remote, SECURITY_IDENTIFICATION).unwrap_err();
    // Any other error, such as a name that is not found, would not show that the pipe refused.
    assert_eq!(error.raw_os_error(), Some(ERROR_ACCESS_DENIED as i32), "{error}");

    let low = name.clone();
    std::thread::spawn(move || {
        act_with_low_integrity();
        let error = connect(&low, SECURITY_IDENTIFICATION).unwrap_err();
        assert_eq!(error.kind(), std::io::ErrorKind::PermissionDenied);
        // To read is not allowed either.
        assert!(OpenOptions::new().read(true).open(&low).is_err());
    })
    .join()
    .unwrap();
    works(Program::FastHub);
}

#[test]
fn a_receiver_that_says_nothing_does_not_hold_the_caller() {
    let server = super::server::place(&Identity::of_this_program().unwrap(), Program::FastNotes, true).unwrap();
    let ask = |action| {
        let start = Instant::now();
        let result = ask(Program::FastNotes, &this_file(), &Request { id: "r1".into(), action });
        assert!(matches!(result, Err(Failed::NoAnswer)), "{result:?}");
        start.elapsed()
    };
    let took = ask(Action::Status(Files { files: vec![FileRef::new(r"C:\a.txt")] }));
    assert!((Duration::from_millis(900)..Duration::from_secs(3)).contains(&took), "{took:?}");
    drop(server);
}

#[test]
fn a_receiver_with_a_strange_answer_is_not_believed() {
    let me = Identity::of_this_program().unwrap();
    let server = super::server::place(&me, Program::FastRemote, true).unwrap();
    let until = Until { deadline: Some(Instant::now() + Duration::from_secs(10)), stop: None };
    for reply in [&b"{}"[..], br#"{"version":1,"request_id":"other","code":0}"#, &vec![b' '; MOST + 1]] {
        std::thread::scope(|scope| {
            scope.spawn(|| {
                server.connect(until).unwrap();
                server.receive(MOST, until).unwrap().unwrap();
                // The caller stops listening when the answer is too long.
                _ = server.send(reply, until);
                server.wait_for_end(until);
                // SAFETY: the handle is open.
                unsafe { windows_sys::Win32::System::Pipes::DisconnectNamedPipe(server.handle()) };
            });
            assert!(matches!(ask(Program::FastRemote, &this_file(), &request()), Err(Failed::NoAnswer)));
        });
    }
}

#[test]
fn an_end_that_never_stops_sending_is_given_up_in_time() {
    let server = super::server::place(&Identity::of_this_program().unwrap(), Program::FastVault, true).unwrap();
    let mut pipe = connect(&name(Program::FastVault), SECURITY_IDENTIFICATION).unwrap();
    server.connect(Until { deadline: None, stop: None }).unwrap();
    // It is there to be read, so reading it would complete at once.
    pipe.write_all(&[1, 0, 0, 0, b'a']).unwrap();
    let late = Until { deadline: Some(Instant::now()), stop: None };
    assert_eq!(server.receive(MOST, late).unwrap_err().kind(), std::io::ErrorKind::TimedOut);
    assert_eq!(server.send(b"a", late).unwrap_err().kind(), std::io::ErrorKind::TimedOut);
    let stop = Event::new().unwrap();
    stop.set();
    let stopped = Until { deadline: None, stop: Some(&stop) };
    assert_eq!(server.receive(MOST, stopped).unwrap_err().kind(), std::io::ErrorKind::Interrupted);
    assert_eq!(server.send(b"a", stopped).unwrap_err().kind(), std::io::ErrorKind::Interrupted);

    let writing = std::thread::spawn(move || while pipe.write_all(&[0; 4096]).is_ok() {});
    let start = Instant::now();
    server.wait_for_end(Until { deadline: Some(start + Duration::from_millis(200)), stop: None });
    assert!(start.elapsed() < Duration::from_secs(2), "{:?}", start.elapsed());
    drop(server);
    writing.join().unwrap();
}

/// For the rest of this thread.
fn act_with_low_integrity() {
    let (mut token, mut copy) = (null_mut(), null_mut());
    let mut sid = [0usize; 16];
    let mut size = size_of_val(&sid) as u32;
    // SAFETY: Windows fills in the pointers and the SID, whose room is large enough and aligned.
    unsafe {
        ok(OpenProcessToken(GetCurrentProcess(), TOKEN_ALL_ACCESS, &mut token)).unwrap();
        let token = owned(token).unwrap();
        ok(DuplicateTokenEx(raw(&token), TOKEN_ALL_ACCESS, null_mut(), SecurityImpersonation, TokenPrimary, &mut copy))
            .unwrap();
        let copy = owned(copy).unwrap();
        ok(CreateWellKnownSid(WinLowLabelSid, null_mut(), sid.as_mut_ptr().cast(), &mut size)).unwrap();
        let label = SID_AND_ATTRIBUTES { Sid: sid.as_mut_ptr().cast(), Attributes: SE_GROUP_INTEGRITY as u32 };
        let label = TOKEN_MANDATORY_LABEL { Label: label };
        let length = size_of_val(&label) as u32 + size;
        ok(SetTokenInformation(raw(&copy), TokenIntegrityLevel, (&raw const label).cast(), length)).unwrap();
        ok(ImpersonateLoggedOnUser(raw(&copy))).unwrap();
    }
}
