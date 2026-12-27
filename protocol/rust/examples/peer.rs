//! What tests/start.rs starts: a program without a window that takes `word` and, slowly, `status`. It says which way
//! the request came and under which id, and ends by itself.
#[cfg(not(windows))]
fn main() {}

#[cfg(windows)]
fn main() {
    use fast_protocol::{capabilities, from_input, Action, Answer, Incoming, Program, Receiver, Request, Server};
    use std::sync::Arc;
    use std::time::Duration;

    struct Peer;

    fn came_by(way: &str, request: &Request) -> Answer {
        let mut result = vec![("way".to_owned(), way.into()), ("id".to_owned(), request.id.clone().into())];
        // More than the buffer of a pipe holds, for a caller that does not read.
        if matches!(&request.action, Action::Word(word) if word.files.len() > 100) {
            result.push(("big".to_owned(), "x".repeat(200_000).into()));
        }
        Answer::with(result.into_iter().collect())
    }

    impl Receiver for Peer {
        fn offers(&self, action: &str) -> bool {
            matches!(action, "word" | "status")
        }

        fn take(&self, request: Request) -> Answer {
            // Longer than a caller waits for `status`.
            if matches!(request.action, Action::Status(_)) {
                std::thread::sleep(Duration::from_secs(3));
            }
            came_by("pipe", &request)
        }
    }

    match std::env::args().nth(1).as_deref() {
        Some("--capabilities") => println!("{}", capabilities(Program::FastVault, "1.0.0", &["word", "status"])),
        Some("--request") => match from_input(Program::FastVault, |action| Peer.offers(action)) {
            Incoming::Done(code) => std::process::exit(code),
            Incoming::Mine(request, reply) => {
                let server = Server::start(Program::FastVault, Arc::new(Peer));
                reply.send(&came_by("start", &request));
                std::thread::sleep(Duration::from_secs(20));
                drop(server);
            }
        },
        _ => std::process::exit(1),
    }
}
