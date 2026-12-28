//! What a picture that does not fit its size costs. In a file of its own, as it replaces the allocator.
use std::alloc::{GlobalAlloc, Layout, System};
use std::cell::Cell;

use fast_protocol::Image;

thread_local! {
    /// The most that this thread has asked for at once.
    static LARGEST: Cell<usize> = const { Cell::new(0) };
}

struct Watched;

// SAFETY: everything is handed on to the allocator of the system.
unsafe impl GlobalAlloc for Watched {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        LARGEST.set(LARGEST.get().max(layout.size()));
        // SAFETY: as promised by the caller.
        unsafe { System.alloc(layout) }
    }

    unsafe fn dealloc(&self, place: *mut u8, layout: Layout) {
        // SAFETY: as promised by the caller.
        unsafe { System.dealloc(place, layout) }
    }
}

#[global_allocator]
static ALLOCATOR: Watched = Watched;

#[test]
fn nothing_is_reserved_for_a_picture_that_does_not_fit_its_size() {
    let picture = |width| Image { width, height: 1, pixels: "AAAA".repeat(100_000) };
    for width in [99_999, 100_001, 0, u64::MAX] {
        let picture = picture(width);
        LARGEST.set(0);
        assert_eq!(picture.bytes(), None, "{width}");
        assert_eq!(LARGEST.get(), 0, "{width}");
    }
    assert_eq!(picture(100_000).bytes().map(|bytes| bytes.len()), Some(300_000));
}
