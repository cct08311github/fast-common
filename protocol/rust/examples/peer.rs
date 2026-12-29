//! What tests/start.rs starts: a program without a window that takes `word` and, slowly, `status`. It says which way
//! the request came, under which id and, through the pipe, from which process, and ends by itself: after 60 s, or once
//! it has answered a request with the id "end" that came through the pipe, so that a test leaves none behind.
//! With FAST_PEER_CRT set it loads the shared C runtimes, says after --request for them and for its own what became of
//! the handles that each noted, writes through them, and stays 20 s; "shared" gives each the handle of standard output
//! for standard error first. With FAST_PEER_CRT_LATE naming a copy of a C runtime it loads that one afterwards and says
//! what it noted.
//! It takes `lock` as well, and with `--wait` it only runs until its input ends.
//! With `--ask` and the program file of the peer in C#, it asks that one and prints which process that one saw.
#[cfg(not(windows))]
fn main() {}

#[cfg(windows)]
fn main() {
    use fast_protocol::{
        ask, capabilities, from_input, Action, Answer, FileRef, Files, Incoming, Program, Receiver, Request, Server,
    };
    use std::sync::mpsc::{self, Sender};
    use std::sync::Arc;
    use std::time::Duration;

    struct Peer(Sender<()>);

    fn came_by(way: &str, request: &Request, caller: Option<u32>) -> Answer {
        let mut result = vec![("way".to_owned(), way.into()), ("id".to_owned(), request.id.clone().into())];
        result.extend(caller.map(|caller| ("caller".to_owned(), caller.into())));
        // More than the buffer of a pipe holds, for a caller that does not read.
        if matches!(&request.action, Action::Word(word) if word.files.len() > 100) {
            result.push(("big".to_owned(), "x".repeat(200_000).into()));
        }
        Answer::with(result.into_iter().collect())
    }

    impl Receiver for Peer {
        fn offers(&self, action: &str) -> bool {
            matches!(action, "word" | "status" | "lock")
        }

        fn take(&self, request: Request, caller: u32) -> Answer {
            // Longer than a caller waits for `status`.
            if matches!(request.action, Action::Status(_)) {
                std::thread::sleep(Duration::from_secs(3));
            }
            if request.id == "end" {
                _ = self.0.send(());
            }
            came_by("pipe", &request, Some(caller))
        }
    }

    use std::ffi::{c_int, CStr};

    extern "C" {
        fn _get_osfhandle(number: c_int) -> isize;
        fn _open_osfhandle(handle: isize, how: c_int) -> c_int;
        fn _write(number: c_int, bytes: *const u8, count: u32) -> c_int;
        fn _close(number: c_int) -> c_int;
    }

    type GetOsfhandle = unsafe extern "C" fn(c_int) -> isize;
    type OpenOsfhandle = unsafe extern "C" fn(isize, c_int) -> c_int;
    type Write = unsafe extern "C" fn(c_int, *const u8, u32) -> c_int;
    type Close = unsafe extern "C" fn(c_int) -> c_int;

    struct Runtime {
        get_osfhandle: GetOsfhandle,
        open_osfhandle: OpenOsfhandle,
        write: Write,
        close: Close,
    }

    impl Runtime {
        fn handles(&self) -> [isize; 3] {
            // SAFETY: the three numbers are open.
            [0, 1, 2].map(|number| unsafe { (self.get_osfhandle)(number) })
        }
    }

    /// A shared C runtime of Windows, loaded now if it was not yet.
    fn shared(name: &str) -> Runtime {
        use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryExW, LOAD_LIBRARY_SEARCH_SYSTEM32};
        let name: Vec<u16> = name.encode_utf16().chain([0]).collect();
        // SAFETY: a library of Windows, and the name ends with a zero.
        let module = unsafe { LoadLibraryExW(name.as_ptr(), std::ptr::null_mut(), LOAD_LIBRARY_SEARCH_SYSTEM32) };
        assert!(!module.is_null());
        // SAFETY: as above.
        let find = |function: &CStr| unsafe { GetProcAddress(module, function.as_ptr().cast()) }.unwrap();
        type Found = unsafe extern "system" fn() -> isize;
        // SAFETY: the C runtime of Windows declares the functions like this.
        unsafe {
            Runtime {
                get_osfhandle: std::mem::transmute::<Found, GetOsfhandle>(find(c"_get_osfhandle")),
                open_osfhandle: std::mem::transmute::<Found, OpenOsfhandle>(find(c"_open_osfhandle")),
                write: std::mem::transmute::<Found, Write>(find(c"_write")),
                close: std::mem::transmute::<Found, Close>(find(c"_close")),
            }
        }
    }

    let (end, ended) = mpsc::channel();
    let peer = Arc::new(Peer(end));
    match std::env::args().nth(1).as_deref() {
        Some("--capabilities") => println!("{}", capabilities(Program::FastVault, "1.0.0", &["word", "status"])),
        Some("--request") if std::env::var_os("FAST_PEER_CRT").is_some() => {
            use windows_sys::Win32::System::Console::{
                GetStdHandle, SetStdHandle, STD_ERROR_HANDLE, STD_OUTPUT_HANDLE,
            };
            let linked = Runtime {
                get_osfhandle: _get_osfhandle,
                open_osfhandle: _open_osfhandle,
                write: _write,
                close: _close,
            };
            let runtimes = [linked, shared("ucrtbase.dll"), shared("msvcrt.dll")];
            if std::env::var_os("FAST_PEER_CRT").is_some_and(|how| how == "shared") {
                // SAFETY: nothing else uses standard error, and the runtimes take the handle of standard output. All are
                // closed before any takes it: nothing may get the closed number in between.
                unsafe {
                    let output = GetStdHandle(STD_OUTPUT_HANDLE);
                    for runtime in &runtimes {
                        (runtime.close)(2);
                    }
                    for runtime in &runtimes {
                        if (runtime.open_osfhandle)(output as isize, 0) != 2 {
                            std::process::exit(3);
                        }
                    }
                    if SetStdHandle(STD_ERROR_HANDLE, output) == 0 {
                        std::process::exit(3);
                    }
                }
            }
            let noted: Vec<_> = runtimes.iter().map(Runtime::handles).collect();
            let reply = match from_input(Program::FastVault, |action| peer.offers(action)) {
                Incoming::Done(code) => std::process::exit(code),
                Incoming::Mine(_, reply) => reply,
            };
            // Written before the answer, while the pipe is open: what got into it would stand in front of the answer.
            let said: Vec<serde_json::Value> = runtimes
                .iter()
                .zip(noted)
                .map(|(runtime, noted)| {
                    let now = runtime.handles();
                    let turned = [0, 1, 2].map(|number| now[number] != noted[number]);
                    // SAFETY: the numbers are open, and the bytes are there.
                    let written = [1, 2].map(|number| unsafe { (runtime.write)(number, b"crt".as_ptr(), 3) });
                    serde_json::json!({ "turned": turned, "written": written })
                })
                .collect();
            let mut result = vec![("runtimes".to_owned(), said.into())];
            if let Ok(late) = std::env::var("FAST_PEER_CRT_LATE") {
                result.push(("late".to_owned(), shared(&late).handles().to_vec().into()));
            }
            reply.send(&Answer::with(result.into_iter().collect()));
            std::thread::sleep(Duration::from_secs(20));
        }
        Some("--request") => match from_input(Program::FastVault, |action| peer.offers(action)) {
            Incoming::Done(code) => std::process::exit(code),
            // No window after `lock`.
            Incoming::Mine(request, reply) if matches!(request.action, Action::Lock {}) => {
                reply.send(&came_by("start", &request, None));
            }
            Incoming::Mine(request, reply) => {
                let server = Server::start(Program::FastVault, peer.clone());
                reply.send(&came_by("start", &request, None));
                if ended.recv_timeout(Duration::from_secs(60)).is_ok() {
                    // The answer is on its way, and dropping the server would cut it off.
                    std::thread::sleep(Duration::from_secs(2));
                }
                drop(server);
            }
        },
        // Only runs until its input ends.
        Some("--wait") => _ = std::io::copy(&mut std::io::stdin(), &mut std::io::sink()),
        Some("--ask") => {
            let file = std::path::PathBuf::from(std::env::args_os().nth(2).unwrap_or_default());
            let files = vec![FileRef::new(r"C:\a.pdf")];
            let request = Request { id: "asked".into(), action: Action::Word(Files { files }) };
            match ask(Program::FastPdf, &file, &request) {
                Ok(answer) => println!("{}", answer.result["caller"]),
                Err(_) => std::process::exit(3),
            }
        }
        _ => std::process::exit(1),
    }
}
