//! Every program in C# asks `ole32.dll` to prepare its threads for COM. That library needs those for windows and
//! graphics, which cannot load without the system calls that the container takes away, so the program would end before
//! its first line. These functions are linked in place of the ones of Windows. They say that COM is ready and that
//! nothing can be made with it, which is true of a reader: it has no COM objects.
//!
//! See `Fast.Sandbox.Reader.targets` for how they get into a program.
#![cfg(windows)]
#![allow(non_snake_case, non_upper_case_globals)]
use std::ffi::c_void;

type Number = u32;
type Pointer = *const c_void;
type Out = *mut c_void;

const DONE: i32 = 0;
const NOT_REGISTERED: i32 = 0x8004_0154_u32 as i32; // REGDB_E_CLASSNOTREG
const NOT_POSSIBLE: i32 = 0x8000_4001_u32 as i32; // E_NOTIMPL

/// The function itself, and the pointer to it through which functions of a library are called.
macro_rules! instead_of {
    ($name:ident, $pointer:ident, ($($kind:ty),*), $answer:ty, $value:expr) => {
        #[no_mangle]
        extern "system" fn $name($(_: $kind),*) -> $answer {
            $value
        }
        #[no_mangle]
        static $pointer: extern "system" fn($($kind),*) -> $answer = $name;
    };
}

instead_of!(CoInitializeEx, __imp_CoInitializeEx, (Pointer, Number), i32, DONE);
instead_of!(CoUninitialize, __imp_CoUninitialize, (), (), ());
instead_of!(CoCreateInstance, __imp_CoCreateInstance, (Pointer, Pointer, Number, Pointer, Out), i32, NOT_REGISTERED);
// Only for threads that have windows.
instead_of!(
    CoWaitForMultipleHandles,
    __imp_CoWaitForMultipleHandles,
    (Number, Number, Number, Pointer, Out),
    i32,
    NOT_POSSIBLE
);

/// Programs in C# check that their threads are what they asked for: none has windows, so all are in the common group.
///
/// # Safety
/// Both must point to a number or be null.
#[no_mangle]
unsafe extern "system" fn CoGetApartmentType(kind: *mut i32, more: *mut i32) -> i32 {
    const COMMON: i32 = 1; // APTTYPE_MTA
    for (place, value) in [(kind, COMMON), (more, 0)] {
        if !place.is_null() {
            // SAFETY: promised by the caller.
            unsafe { place.write(value) };
        }
    }
    DONE
}

#[no_mangle]
static __imp_CoGetApartmentType: unsafe extern "system" fn(*mut i32, *mut i32) -> i32 = CoGetApartmentType;
