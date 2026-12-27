//! What tests/start.rs starts: a program without a window that takes `word`. It says which way the request came and
//! ends by itself.
#[cfg(not(windows))]
fn main() {}

#[cfg(windows)]
fn main() {
    use fast_protocol::{capabilities, from_input, Action, Answer, Incoming, Program, Receiver, Server};
    use std::sync::Arc;
    use std::time::Duration;

    struct Peer;

    fn came_by(way: &str) -> Answer {
        Answer::with([("way".to_owned(), way.into())].into_iter().collect())
    }

    impl Receiver for Peer {
        fn offers(&self, action: &str) -> bool {
            action == "word"
        }

        fn take(&self, _: Action) -> Answer {
            came_by("pipe")
        }
    }

    match std::env::args().nth(1).as_deref() {
        Some("--capabilities") => println!("{}", capabilities(Program::FastVault, "1.0.0", &["word"])),
        Some("--request") => match from_input(Program::FastVault, |action| Peer.offers(action)) {
            Incoming::Done(code) => std::process::exit(code),
            Incoming::Mine(_, reply) => {
                let server = Server::start(Program::FastVault, Arc::new(Peer));
                reply.send(&came_by("start"));
                std::thread::sleep(Duration::from_secs(6));
                drop(server);
            }
        },
        _ => std::process::exit(1),
    }
}
