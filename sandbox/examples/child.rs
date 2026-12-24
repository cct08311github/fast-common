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
        "memory" => {
            let mut all: Vec<Vec<u8>> = Vec::new();
            loop {
                all.push(vec![1; 1 << 20]);
            }
        }
        "environment" => {
            for (name, value) in std::env::vars_os() {
                println!("{}={}", name.to_string_lossy(), value.to_string_lossy());
            }
        }
        "leave" => std::fs::write(line(&mut input), "something").unwrap(),
        "look" => print!("{}", std::fs::read_to_string(line(&mut input)).unwrap_or("nothing".into())),
        _ => std::process::exit(3),
    }
}
