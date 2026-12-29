//! What tests/start.rs starts: a program without a window that takes `word` and, slowly, `status`. It says which way
//! the request came, under which id and, through the pipe, from which process, and ends by itself: after 60 s, or once
//! it has answered a request with the id "end" that came through the pipe, so that a test leaves none behind.
//! With FAST_PEER_KEPT set the answer to --request also says of which kind the two handles that it was given are then.
//! A copy named `says-<how>-…` answers --request without reading it and writes to standard output itself: "whole" gives
//! an answer and stays 20 s, "more" goes on after it, "long" says more than allowed and stays, and "cut" and "plain" end
//! after half of an answer and after one without its length.
//! It takes `lock` as well, and with `--wait` it only runs until its input ends.
//! With `--ask` and the program file of the peer in C#, it asks that one and prints which process that one saw.
#[cfg(not(windows))]
fn main() {}

#[cfg(windows)]
fn main() {
    use fast_protocol::{
        ask, capabilities, from_input, Action, Answer, Code, FileRef, Files, Incoming, Program, Receiver, Request,
        Server,
    };
    use std::sync::mpsc::{self, Sender};
    use std::sync::Arc;
    use std::time::Duration;
    use windows_sys::Win32::Storage::FileSystem::GetFileType;
    use windows_sys::Win32::System::Console::{GetStdHandle, STD_INPUT_HANDLE, STD_OUTPUT_HANDLE};

    /// What the name of this file asks it to say.
    fn says() -> Option<String> {
        let name = std::env::current_exe().ok()?.file_stem()?.to_str()?.to_owned();
        Some(name.strip_prefix("says-")?.split('-').next()?.to_owned())
    }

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

    let (end, ended) = mpsc::channel();
    let peer = Arc::new(Peer(end));
    match std::env::args().nth(1).as_deref() {
        Some("--capabilities") => println!("{}", capabilities(Program::FastVault, "1.0.0", &["word", "status"])),
        Some("--request") if says().is_some() => {
            use std::io::Write;
            let how = says().unwrap_or_default();
            let text = Answer::from(Code::TAKEN).to_text("r1");
            let length = if how == "long" { u32::MAX } else { text.len() as u32 }.to_le_bytes();
            let said = match how.as_str() {
                "plain" => text,
                "cut" => [&length[..], &text[..text.len() / 2]].concat(),
                "more" => [&length[..], &text, b"more"].concat(),
                _ => [&length[..], &text].concat(),
            };
            let mut output = std::io::stdout();
            _ = output.write_all(&said).and_then(|()| output.flush());
            if how != "cut" && how != "plain" {
                std::thread::sleep(Duration::from_secs(20));
            }
        }
        Some("--request") => {
            // SAFETY: only asked for.
            let given = [STD_INPUT_HANDLE, STD_OUTPUT_HANDLE].map(|which| unsafe { GetStdHandle(which) });
            match from_input(Program::FastVault, |action| peer.offers(action)) {
                Incoming::Done(code) => std::process::exit(code),
                // No window after `lock`.
                Incoming::Mine(request, reply) if matches!(request.action, Action::Lock {}) => {
                    reply.send(&came_by("start", &request, None));
                }
                Incoming::Mine(request, reply) => {
                    let server = Server::start(Program::FastVault, peer.clone());
                    let mut answer = came_by("start", &request, None);
                    if std::env::var_os("FAST_PEER_KEPT").is_some() {
                        // SAFETY: only asked about.
                        let kinds = given.map(|handle| unsafe { GetFileType(handle) });
                        answer.result.insert("kept".to_owned(), kinds.to_vec().into());
                    }
                    reply.send(&answer);
                    if ended.recv_timeout(Duration::from_secs(60)).is_ok() {
                        // The answer is on its way, and dropping the server would cut it off.
                        std::thread::sleep(Duration::from_secs(2));
                    }
                    drop(server);
                }
            }
        }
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
