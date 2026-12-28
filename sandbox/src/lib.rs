//! Starts a small program that reads untrusted data with as few rights as Windows allows.
//!
//! The program gets one pipe to read from and one to write to, and nothing else: no file, no network, no window, no
//! child process. The exceptions are a folder and a registry key that Windows makes for each container, new for each
//! start, and one folder that the caller may name, for reading only. There is no way to start it with less protection
//! by accident: a limit that Windows does not accept fails the start, and those that decide what the program may reach
//! are read back while it is still suspended. When one of them is missing, the program is ended.
#![cfg(windows)]

mod ffi;
mod limits;
mod start;
mod win;

pub use start::{forget, start, Child, Failure, Kind, Launch, Step};
