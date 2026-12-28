//! What went wrong is also noted when no memory is left, or when it is damaged, so noting it may not ask for any.

use std::alloc::{GlobalAlloc, Layout, System};
use std::cell::Cell;

struct Counted;

thread_local!(static ASKED: Cell<u32> = const { Cell::new(0) });

// SAFETY: the system does the work.
unsafe impl GlobalAlloc for Counted {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        ASKED.set(ASKED.get() + 1);
        unsafe { System.alloc(layout) }
    }

    unsafe fn dealloc(&self, at: *mut u8, layout: Layout) {
        unsafe { System.dealloc(at, layout) }
    }
}

#[global_allocator]
static MEMORY: Counted = Counted;

#[test]
fn errors_and_crashes_are_noted_without_asking_for_memory() {
    let folder = std::path::Path::new(env!("CARGO_TARGET_TMPDIR")).join("memory");
    let _ = std::fs::remove_dir_all(&folder);
    std::fs::create_dir_all(&folder).unwrap();
    assert!(fast_log::start(&folder, "1"));

    let before = ASKED.get();
    for code in 0..1000 {
        fast_log::error("Keys", code);
    }
    assert_eq!(ASKED.get(), before);
    fast_log::panicked(Some(std::panic::Location::caller()));
    assert_eq!(ASKED.get(), before);
    #[cfg(windows)]
    fast_log::faulted(-1073741819, 1);
    assert_eq!(ASKED.get(), before);

    let text = std::fs::read_to_string(folder.join("Logs").join("errors.log")).unwrap();
    assert!(text.contains("stage=Keys") && text.contains("stage=Panic"), "{text}");
    assert!(!cfg!(windows) || text.contains("stage=Fault code=0xC0000005"), "{text}");
}
