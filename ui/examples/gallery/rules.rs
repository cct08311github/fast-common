//! The parts of the gallery that need no window, so that they are tested anywhere.
use std::ffi::OsString;
use std::path::PathBuf;

pub const USAGE: &str = "usage: gallery [--theme light|dark|contrast] [--scale 0.5..4] [--png out.png]";

#[derive(Clone, Copy, PartialEq, Debug, Default)]
pub enum Scheme {
    #[default]
    Light,
    Dark,
    Contrast,
}

/// What the command line asks for.
#[derive(Debug, PartialEq)]
pub struct Options {
    pub png: Option<PathBuf>,
    pub scheme: Scheme,
    pub scale: f32,
}

/// `None` for an argument that is not known, or a value that is missing or cannot be used.
pub fn options(mut args: impl Iterator<Item = OsString>) -> Option<Options> {
    let mut o = Options { png: None, scheme: Scheme::Light, scale: 1.0 };
    while let Some(a) = args.next() {
        // Another option is not a value.
        let value = args.next().filter(|v| !v.is_empty() && !v.to_str().is_some_and(|v| v.starts_with("--")))?;
        match (a.to_str()?, value.to_str()) {
            ("--png", _) => o.png = Some(PathBuf::from(&value)),
            ("--theme", Some("light")) => o.scheme = Scheme::Light,
            ("--theme", Some("dark")) => o.scheme = Scheme::Dark,
            ("--theme", Some("contrast")) => o.scheme = Scheme::Contrast,
            ("--scale", Some(s)) => o.scale = s.parse().ok().filter(|s| (0.5..=4.0).contains(s))?,
            _ => return None,
        }
    }
    Some(o)
}

/// Whether a `WM_KEYDOWN` with this `lParam` comes from a key that is being held.
pub fn repeated(lparam: isize) -> bool {
    lparam & (1 << 30) != 0
}
