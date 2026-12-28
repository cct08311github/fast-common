//! For `tests/crash.rs`: a panic that the program tries to catch, in the build the tools are made with.
use std::path::Path;

fn main() {
    let folder = std::env::args_os().nth(1).expect("a folder");
    assert!(fast_log::start(Path::new(&folder), "1"));
    fast_log::catch_crashes();
    let _ = std::panic::catch_unwind(|| panic!("the password is sesame"));
    std::process::exit(7);
}
