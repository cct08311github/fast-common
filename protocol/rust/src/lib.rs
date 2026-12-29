//! How the Fast tools talk to each other. The description is `protocol/SPEC.md`; section numbers refer to it.
mod answer;
#[cfg(any(windows, test))]
mod frame;
mod path;
mod request;
mod text;
#[cfg(windows)]
mod windows;

pub use answer::{shown, Answer, Code};
pub use path::is_accepted as is_path_accepted;
pub use request::*;
#[cfg(windows)]
pub use windows::{ask, capabilities_of, from_input, start_with, Failed, Incoming, Receiver, Reply, Server};

/// The most bytes of a request or an answer (section 2).
pub const MOST: usize = 1024 * 1024;
/// The most bytes for a program that offers `capture`.
pub const MOST_WITH_CAPTURE: usize = 32 * MOST;

/// The programs that take part. Their names are used in the names of the pipes and in `--capabilities`.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Program {
    FastEdit,
    FastFiles,
    FastHub,
    FastNotes,
    FastPdf,
    FastRemote,
    FastVault,
}

impl Program {
    pub fn name(self) -> &'static str {
        match self {
            Self::FastEdit => "FastEdit",
            Self::FastFiles => "FastFiles",
            Self::FastHub => "FastHub",
            Self::FastNotes => "FastNotes",
            Self::FastPdf => "FastPdf",
            Self::FastRemote => "FastRemote",
            Self::FastVault => "FastVault",
        }
    }
}

/// The line that `--capabilities` prints (section 1).
pub fn capabilities(program: Program, version: &str, actions: &[&str]) -> String {
    serde_json::json!({
        "version": 1, "program": program.name(), "program_version": version, "actions": actions,
    })
    .to_string()
}
