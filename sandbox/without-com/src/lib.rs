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

/// Callers may look at what they get back even after a failure, so it is empty and not left as it was.
///
/// # Safety
/// `object` must point to a pointer or be null.
#[no_mangle]
unsafe extern "system" fn CoCreateInstance(_: Pointer, _: Pointer, _: Number, _: Pointer, object: *mut Out) -> i32 {
    if !object.is_null() {
        // SAFETY: promised by the caller.
        unsafe { object.write(std::ptr::null_mut()) };
    }
    NOT_REGISTERED
}

#[no_mangle]
static __imp_CoCreateInstance: unsafe extern "system" fn(Pointer, Pointer, Number, Pointer, *mut Out) -> i32 =
    CoCreateInstance;

/// Only for threads that have windows.
///
/// # Safety
/// `index` must point to a number or be null.
#[no_mangle]
unsafe extern "system" fn CoWaitForMultipleHandles(
    _: Number,
    _: Number,
    _: Number,
    _: Pointer,
    index: *mut Number,
) -> i32 {
    if !index.is_null() {
        // SAFETY: promised by the caller.
        unsafe { index.write(0) };
    }
    NOT_POSSIBLE
}

#[no_mangle]
static __imp_CoWaitForMultipleHandles: unsafe extern "system" fn(Number, Number, Number, Pointer, *mut Number) -> i32 =
    CoWaitForMultipleHandles;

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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_fails_leaves_nothing_behind() {
        let mut object: Out = std::ptr::without_provenance_mut(1);
        let mut index: Number = 7;
        let none = std::ptr::null();
        // SAFETY: both point to what is asked for, or are null.
        unsafe {
            assert_eq!(CoCreateInstance(none, none, 0, none, &mut object), NOT_REGISTERED);
            assert_eq!(CoWaitForMultipleHandles(0, 0, 0, none, &mut index), NOT_POSSIBLE);
            assert_eq!(CoCreateInstance(none, none, 0, none, std::ptr::null_mut()), NOT_REGISTERED);
            assert_eq!(CoWaitForMultipleHandles(0, 0, 0, none, std::ptr::null_mut()), NOT_POSSIBLE);
        }
        assert!(object.is_null());
        assert_eq!(index, 0);
    }

    #[test]
    fn every_thread_is_in_the_common_group() {
        let (mut kind, mut more) = (-1, -1);
        let none = std::ptr::null_mut();
        // SAFETY: both point to a number, or are null.
        unsafe {
            assert_eq!(CoGetApartmentType(&mut kind, &mut more), DONE);
            assert_eq!(CoGetApartmentType(none, none), DONE);
        }
        assert_eq!((kind, more), (1, 0));
    }
}
