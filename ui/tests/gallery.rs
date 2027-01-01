//! What the gallery does without a window.
#[allow(dead_code)]
#[path = "../examples/gallery/rules.rs"]
mod rules;
#[allow(dead_code)]
#[path = "../examples/gallery/typing.rs"]
mod typing;

use fast_ui::ime::{Composition, Event as Composed, Finish};
use fast_ui::input::{Event, Key};
use fast_ui::paint::{Font, Measure, Painter, Rect, Shape};
use fast_ui::theme::LIGHT;
use rules::{dropped, options, past_list, repeated, route, try_again, under, Options, Press, Route, Scheme};
use typing::Typing;

fn parsed(args: &[&str]) -> Option<Options> {
    options(args.iter().map(Into::into))
}

#[test]
fn an_argument_that_cannot_be_followed_is_an_error() {
    assert_eq!(parsed(&[]), Some(Options { png: None, scheme: Scheme::Light, scale: None }));
    let all = parsed(&["--theme", "contrast", "--scale", "1.5", "--png", "a.png"]);
    assert_eq!(all, Some(Options { png: Some("a.png".into()), scheme: Scheme::Contrast, scale: Some(1.5) }));
    for wrong in [
        &["--png"][..],
        &["--png", ""],
        &["--png", "--theme", "dark"],
        &["--theme"],
        &["--theme", "blue"],
        &["--scale", "big"],
        &["--scale", "9"],
        &["--scale", "0"],
        &["--scale", "-1"],
        &["--scale", "NaN"],
        &["--scale", "inf"],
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

#[test]
fn a_held_key_acts_once_but_still_types() {
    let (first, held) = (0x0039_0001, 0x4039_0001);
    for on_widget in [false, true] {
        assert!(dropped(Key::Enter, held, on_widget));
        assert!(!dropped(Key::Enter, first, on_widget) && !dropped(Key::Space, first, on_widget));
        assert!(!dropped(Key::Down, held, on_widget));
    }
    assert!(dropped(Key::Space, held, true));
    assert!(!dropped(Key::Space, held, false));
}

#[test]
fn keys_go_to_the_list_the_widgets_or_the_typing() {
    // Escape also from an edit control, where it has no list to close.
    for key in [Key::Tab, Key::Escape] {
        assert_eq!(route(key, false, false, true), Route::Widgets);
    }
    for key in [Key::Tab, Key::Escape, Key::Enter, Key::Down] {
        assert_eq!(route(key, true, false, true), Route::List);
    }
    for key in [Key::Home, Key::End, Key::Space] {
        assert_eq!(route(key, true, false, true), Route::Typing);
    }
    assert_eq!(route(Key::Enter, false, false, true), Route::Typing);
    assert_eq!(route(Key::Space, false, true, false), Route::Typing);
    assert_eq!(route(Key::Space, false, true, true), Route::Widgets);
}

#[test]
fn what_happens_on_the_message_reaches_nothing_below() {
    let (at, leave, lost) = ((1.0, 2.0), Some(Event::Leave), Some(Event::CaptureLost));
    let (down, moved, up) = (Event::Down(at.0, at.1), Event::Move(at.0, at.1), Event::Up(at.0, at.1));
    let double = Event::DoubleClick(at.0, at.1);
    let mut press = Press::None;
    // A click on it, also the second of two, and a drag that leaves it.
    for first in [down, double] {
        assert_eq!(under(first, true, &mut press), [leave, None]);
        assert_eq!(under(moved, false, &mut press), [leave, None]);
        assert_eq!(under(up, false, &mut press), [lost, leave]);
    }
    assert_eq!(under(moved, true, &mut press), [leave, None]);
    // A drag from below goes on across it, and ends there without a click.
    assert_eq!(under(down, false, &mut press), [Some(down), None]);
    assert_eq!(under(moved, true, &mut press), [Some(moved), None]);
    assert_eq!(under(up, true, &mut press), [lost, leave]);
    // Away from it, everything passes.
    for event in [down, moved, up, Event::CaptureLost, Event::Leave] {
        assert_eq!(under(event, false, &mut press), [Some(event), None]);
    }
}

#[test]
fn what_lies_under_an_open_list_is_told_that_the_pointer_is_gone() {
    for event in [Event::Move(1.0, 1.0), Event::Leave] {
        assert_eq!(past_list(event), Some(Event::Leave));
    }
    assert_eq!(past_list(Event::Down(1.0, 1.0)), None);
    assert_eq!(past_list(Event::Wheel(1.0)), None);
}

#[test]
fn only_a_lost_device_is_drawn_again_at_once_and_only_once() {
    let mut tried = false;
    assert!(!try_again(false, &mut tried));
    assert!(try_again(true, &mut tried));
    assert!(!try_again(true, &mut tried));
    tried = false;
    assert!(try_again(true, &mut tried));
}

struct Wide;
impl Measure for Wide {
    fn measure(&self, text: &str, font: Font, _: Option<f32>) -> (f32, f32) {
        (text.chars().count() as f32 * 10.0, font.line())
    }
}

fn area() -> Typing {
    let mut t = Typing::default();
    t.rect = Rect::new(0.0, 0.0, 400.0, 32.0);
    t
}

/// The label and the contents of the text area, in drawing order.
fn painted(t: &Typing) -> (String, String) {
    let mut p = Painter::new(LIGHT, 1.0, &Wide);
    t.paint(&mut p, false);
    let words = |s| match s {
        Shape::Text(t) => Some(t.text().to_string()),
        _ => None,
    };
    let mut text = p.finish().into_iter().filter_map(words);
    (text.next().unwrap(), text.next().unwrap_or_default())
}

fn drawn(t: &Typing) -> String {
    painted(t).1
}

fn typed(t: &mut Typing, s: &str) {
    s.encode_utf16().for_each(|u| t.character(u));
}

#[test]
fn the_text_area_takes_pairs_backspace_and_no_more_than_it_holds() {
    let mut t = area();
    // A pair in two messages is one character, and goes as one.
    typed(&mut t, "a\u{1F600}");
    assert_eq!(drawn(&t), "a\u{1F600}");
    t.character(8);
    assert_eq!(drawn(&t), "a");
    // Controls are no text.
    for unit in [9, 13, 27, 127] {
        t.character(unit);
    }
    assert_eq!(drawn(&t), "a");
    // The 25th character pushes the first out.
    typed(&mut t, &"中".repeat(23));
    assert_eq!(drawn(&t), format!("a{}", "中".repeat(23)));
    typed(&mut t, "末");
    assert_eq!(drawn(&t), format!("{}末", "中".repeat(23)));
}

#[test]
fn an_incomplete_result_warns_until_text_is_inserted() {
    use Composed::{Cancelled, Committed, IncompleteResult, Started, Updated};
    let mut t = area();
    t.finished = Some(Finish::Ended);
    typed(&mut t, "a");
    let normal = painted(&t).0;
    let preview = |s: &str| Updated(Composition { text: s.encode_utf16().collect(), cursor: 1, segments: vec![] });
    t.apply(vec![Started, preview("舊")]);
    t.apply(vec![Cancelled, IncompleteResult, Started, preview("新")]);
    let (warning, shown) = painted(&t);
    assert!(warning.contains("未插入") && warning.contains("請重新輸入") && !warning.contains("Ended"));
    assert_eq!(shown, "a新");
    t.apply(vec![Cancelled]);
    assert_eq!(painted(&t), (warning.clone(), "a".into()));
    t.apply(vec![Committed("好".into())]);
    assert_eq!(painted(&t), (normal.clone(), "a好".into()));

    t.apply(vec![IncompleteResult]);
    t.drop_composition();
    t.character(13);
    t.character(0xD83D);
    assert_eq!(painted(&t), (warning, "a好".into()));
    t.character(0xDE00);
    assert_eq!(painted(&t), (normal, "a好\u{1F600}".into()));
}

#[test]
fn a_cancelled_composition_leaves_nothing() {
    let mut t = area();
    typed(&mut t, "a");
    let text: Vec<u16> = "ㄓㄨ".encode_utf16().collect();
    let composing = || vec![Composed::Updated(Composition { text: text.clone(), cursor: 2, segments: vec![] })];
    t.apply(composing());
    assert_eq!(drawn(&t), "aㄓㄨ");
    t.apply(vec![Composed::Cancelled]);
    assert_eq!(drawn(&t), "a");
    t.apply(composing());
    t.apply(vec![Composed::Committed("注".into())]);
    assert_eq!(drawn(&t), "a注");
}

// Same writer as the gallery, even on systems without Windows Imaging Component.
#[path = "../examples/gallery/output.rs"]
mod output;

#[test]
fn a_failed_write_keeps_the_previous_picture_and_other_files() {
    use std::fs;
    use std::io::{self, Write};

    let folder = std::path::PathBuf::from(format!(".work/png-{}", std::process::id()));
    fs::create_dir_all(".work").unwrap();
    fs::create_dir(&folder).unwrap();
    let path = folder.join("舊圖.png");
    fs::write(&path, b"original").unwrap();
    let other = folder.join(format!(".gallery-{}-0.tmp", std::process::id()));
    fs::write(&other, b"busy").unwrap();

    let failure = output::replace(&path, |file| {
        file.write_all(b"partial")?;
        assert_eq!(fs::read(&path)?, b"original");
        Err(io::Error::other("write interrupted"))
    });
    assert_eq!(failure.unwrap_err().to_string(), "write interrupted");
    assert_eq!(fs::read(&path).unwrap(), b"original");
    assert_eq!(fs::read_dir(&folder).unwrap().count(), 2);

    output::replace(&path, |file| file.write_all(b"complete")).unwrap();
    assert_eq!(fs::read(&path).unwrap(), b"complete");
    assert_eq!(fs::read(&other).unwrap(), b"busy");
    let dir = folder.join("folder");
    fs::create_dir(&dir).unwrap();
    assert!(output::replace(&dir, |file| file.write_all(b"image")).is_err());
    assert!(dir.is_dir());
    assert_eq!(fs::read_dir(&folder).unwrap().count(), 3);
    fs::remove_dir(&dir).unwrap();
    fs::remove_file(other).unwrap();
    fs::remove_file(path).unwrap();
    fs::remove_dir(folder).unwrap();
}
