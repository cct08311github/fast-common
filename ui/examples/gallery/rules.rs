//! The parts of the gallery that need no window, so that they are tested anywhere.
use fast_ui::input::{Event, Key};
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
    /// `None` for the window's own, and 1 for a picture.
    pub scale: Option<f32>,
}

/// `None` for an argument that is not known, or a value that is missing or cannot be used.
pub fn options(mut args: impl Iterator<Item = OsString>) -> Option<Options> {
    let mut o = Options { png: None, scheme: Scheme::Light, scale: None };
    while let Some(a) = args.next() {
        // Another option is not a value.
        let value = args.next().filter(|v| !v.is_empty() && !v.to_str().is_some_and(|v| v.starts_with("--")))?;
        match (a.to_str()?, value.to_str()) {
            ("--png", _) => o.png = Some(PathBuf::from(&value)),
            ("--theme", Some("light")) => o.scheme = Scheme::Light,
            ("--theme", Some("dark")) => o.scheme = Scheme::Dark,
            ("--theme", Some("contrast")) => o.scheme = Scheme::Contrast,
            ("--scale", Some(s)) => o.scale = Some(s.parse().ok().filter(|s| (0.5..=4.0).contains(s))?),
            _ => return None,
        }
    }
    Some(o)
}

/// Whether a `WM_KEYDOWN` with this `lParam` comes from a key that is being held.
pub fn repeated(lparam: isize) -> bool {
    lparam & (1 << 30) != 0
}

/// Whether to drop a `WM_KEYDOWN` of a held key, so that it acts once: every repeat of
/// Enter, and those of Space where it would press a widget rather than type.
pub fn dropped(key: Key, lparam: isize, on_widget: bool) -> bool {
    repeated(lparam) && (key == Key::Enter || key == Key::Space && on_widget)
}

/// Who gets a key.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Route {
    /// The open list.
    List,
    /// The widgets, and the message.
    Widgets,
    /// The edit control or the text area that has the keyboard.
    Typing,
}

/// `listing` while a list is open, `here` when the key is for the window itself and not
/// an edit control, `focused` when a widget has the focus. Tab and Escape also leave an
/// edit control.
pub fn route(key: Key, listing: bool, here: bool, focused: bool) -> Route {
    if listing && !matches!(key, Key::Home | Key::End | Key::Space) {
        Route::List
    } else if matches!(key, Key::Tab | Key::Escape) || here && focused {
        Route::Widgets
    } else {
        Route::Typing
    }
}

/// Where the press of the mouse button that is still down started.
#[derive(Clone, Copy, PartialEq, Debug, Default)]
pub enum Press {
    /// The button is up.
    #[default]
    None,
    /// On the message, which lies on top.
    OnTop,
    /// On what lies under it.
    Below,
}

/// What the widgets under the message get of an event; `over` says whether the pointer is
/// on the message. Nothing done there reaches them, and they let go of what they hold
/// when the button is released there.
pub fn under(event: Event, over: bool, press: &mut Press) -> [Option<Event>; 2] {
    let hidden = [Some(Event::Leave), None];
    let cancelled = [Some(Event::CaptureLost), Some(Event::Leave)];
    match event {
        Event::Down(..) | Event::DoubleClick(..) => {
            *press = if over { Press::OnTop } else { Press::Below };
            if over {
                return hidden;
            }
        }
        Event::Move(..) if *press == Press::OnTop || (*press == Press::None && over) => return hidden,
        Event::Up(..) => {
            if std::mem::take(press) == Press::OnTop || over {
                return cancelled;
            }
        }
        Event::CaptureLost => *press = Press::None,
        _ => {}
    }
    [Some(event), None]
}

/// What lies under an open list gets of an event the list takes for itself: the pointer
/// is not on it, wherever it goes.
pub fn past_list(event: Event) -> Option<Event> {
    matches!(event, Event::Move(..) | Event::Leave).then_some(Event::Leave)
}

/// Whether to draw again at once after a frame failed: once for a lost device, never for
/// another failure, which would only come again. Clear `tried` after a good frame.
pub fn try_again(lost: bool, tried: &mut bool) -> bool {
    lost && !std::mem::replace(tried, true)
}
