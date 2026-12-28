//! What tests/start.rs starts: a program without a window that takes `word` and, slowly, `status`. It says which way
//! the request came, under which id and, through the pipe, from which process, and ends by itself: after 60 s, or once
//! it has answered a request with the id "end" that came through the pipe, so that a test leaves none behind.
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

    let (end, ended) = mpsc::channel();
    let peer = Arc::new(Peer(end));
    match std::env::args().nth(1).as_deref() {
        Some("--capabilities") => println!("{}", capabilities(Program::FastVault, "1.0.0", &["word", "status"])),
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
