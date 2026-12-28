//! Alone in its program: the setting that keeps the messages of Windows away belongs to the whole program that starts
//! others, so another test that starts something would change it as well.
#![cfg(windows)]
use fast_sandbox::{forget, start, Kind, Launch};
use windows_sys::Win32::System::Diagnostics::Debug::{GetErrorMode, SetErrorMode, SEM_NOOPENFILEERRORBOX};

#[test]
fn starts_at_the_same_time_leave_the_setting_as_it_was() {
    let tests = std::env::current_exe().unwrap();
    let program = tests.parent().unwrap().parent().unwrap().join(r"examples\child.exe");
    // Not nothing, so that a start which leaves nothing behind is noticed, and not all that a start sets.
    // SAFETY: a number only.
    unsafe { SetErrorMode(SEM_NOOPENFILEERRORBOX) };
    std::thread::scope(|scope| {
        for i in 0..8 {
            let program = &program;
            scope.spawn(move || {
                let container = format!("Fast.Test.Together.{i}");
                for _ in 0..5 {
                    let launch =
                        Launch { program, container: &container, kind: Kind::Strict, memory: 64 << 20, folder: None };
                    drop(start(&launch).unwrap_or_else(|e| panic!("{e}")));
                }
                forget(&container).unwrap();
            });
        }
    });
    // SAFETY: as above.
    assert_eq!(unsafe { GetErrorMode() }, SEM_NOOPENFILEERRORBOX);
}
