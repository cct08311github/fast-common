//! What the tests in tests/start.rs run inside the container. The first line of the input says what to do.
use std::io::{BufRead, Read, Write};

fn line(input: &mut impl BufRead) -> String {
    let mut line = String::new();
    input.read_line(&mut line).unwrap();
    line.trim_end().to_owned()
}

fn main() {
    let mut input = std::io::stdin().lock();
    match line(&mut input).as_str() {
        "echo" => {
            let mut rest = Vec::new();
            input.read_to_end(&mut rest).unwrap();
            std::io::stdout().write_all(&rest).unwrap();
        }
        "sleep" => loop {
            std::thread::park();
        },
        // Takes as many MiB as the next line says.
        "memory" => {
            let count: usize = line(&mut input).parse().unwrap();
            let all: Vec<Vec<u8>> = (0..count).map(|_| vec![1; 1 << 20]).collect();
            print!("{}", std::hint::black_box(all).len());
        }
        "environment" => {
            for (name, value) in std::env::vars_os() {
                println!("{}={}", name.to_string_lossy(), value.to_string_lossy());
            }
        }
        // Says "written", or the error number of Windows.
        "leave" => match std::fs::write(line(&mut input), "something") {
            Ok(()) => print!("written"),
            Err(e) => print!("{}", e.raw_os_error().unwrap_or(0)),
        },
        "look" => print!("{}", std::fs::read_to_string(line(&mut input)).unwrap_or("nothing".into())),
        // Reads through a handle of the program that started this one, by its number. The first line shows that it got
        // this far: a number that stands for nothing here ends the program.
        "peek" => {
            let handle = line(&mut input).parse().unwrap();
            println!("reading");
            print!("{}", peek(handle));
        }
        "load" => {
            for name in line(&mut input).split(' ') {
                println!("{name} {}", load(name));
            }
        }
        _ => std::process::exit(3),
    }
}

/// What can be read there, or nothing.
#[cfg(windows)]
fn peek(handle: usize) -> String {
    use std::os::windows::io::FromRawHandle;
    // SAFETY: only read from, and never closed here.
    let file = std::mem::ManuallyDrop::new(unsafe { std::fs::File::from_raw_handle(handle as _) });
    let mut all = [0; 64];
    let count = (&*file).read(&mut all).unwrap_or(0);
    String::from_utf8_lossy(&all[..count]).into_owned()
}

#[cfg(not(windows))]
fn peek(_: usize) -> String {
    String::new()
}

/// 0, or the error number of Windows.
#[cfg(windows)]
fn load(name: &str) -> u32 {
    use windows_sys::Win32::{Foundation::GetLastError, System::LibraryLoader::*};
    let name: Vec<u16> = name.encode_utf16().chain([0]).collect();
    // SAFETY: the name ends with a zero, and libraries of Windows run nothing harmful when they are loaded.
    unsafe {
        if LoadLibraryExW(name.as_ptr(), std::ptr::null_mut(), LOAD_LIBRARY_SEARCH_SYSTEM32).is_null() {
            GetLastError()
        } else {
            0
        }
    }
}

#[cfg(not(windows))]
fn load(_: &str) -> u32 {
    0
}
