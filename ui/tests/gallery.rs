//! What the gallery does without a window.
#[allow(dead_code)]
#[path = "../examples/gallery/rules.rs"]
mod rules;

use rules::{options, repeated, Options, Scheme};

fn parsed(args: &[&str]) -> Option<Options> {
    options(args.iter().map(Into::into))
}

#[test]
fn an_argument_that_cannot_be_followed_is_an_error() {
    assert_eq!(parsed(&[]), Some(Options { png: None, scheme: Scheme::Light, scale: 1.0 }));
    let all = parsed(&["--theme", "contrast", "--scale", "1.5", "--png", "a.png"]);
    assert_eq!(all, Some(Options { png: Some("a.png".into()), scheme: Scheme::Contrast, scale: 1.5 }));
    for wrong in [
        &["--png"][..],
        &["--png", ""],
        &["--png", "--theme", "dark"],
        &["--theme"],
        &["--theme", "blue"],
        &["--scale", "big"],
        &["--scale", "9"],
        &["--shade", "dark"],
        &["a.png"],
    ] {
        assert_eq!(parsed(wrong), None, "{wrong:?}");
    }
}

#[test]
fn a_held_key_is_told_from_a_press() {
    assert!(!repeated(0x001C_0001));
    assert!(repeated(0x401C_0001));
}
