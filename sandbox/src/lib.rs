//! Starts a small program that reads untrusted data with as few rights as Windows allows.
//!
//! The program gets one pipe to read from and one to write to, and nothing else: no file, no network, no window, no
//! child process. The exceptions are a folder and a registry key that Windows makes for each container, new for each
//! start, and one folder that the caller may name, for reading only. There is no way to start it with less protection
//! by accident: every limit is read back from Windows while the program is still suspended, and when one is missing it
//! is ended and the start fails.
#![cfg(windows)]

mod ffi;
mod limits;
mod start;
mod win;

pub use start::{forget, start, Child, Failure, Kind, Launch, Step};
