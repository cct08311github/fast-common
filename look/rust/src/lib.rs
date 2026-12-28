//! How the Fast tools look and which keys they share.
//! Made by look/make.py from look/look.json. Do not edit by hand.
#![cfg_attr(rustfmt, rustfmt_skip)]

/// Every color by what it is for, as 0xRRGGBB.
pub struct Palette {
    /// Behind everything.
    pub back: u32,
    /// Behind content: lists, texts, cards.
    pub pane: u32,
    /// Behind bars and headings of columns.
    pub head: u32,
    /// Under the pointer.
    pub hover: u32,
    /// While a button is held down.
    pub pressed: u32,
    /// A selected row.
    pub selected: u32,
    /// Selected text. Only ink on it.
    pub selection: u32,
    /// Behind a hit, and for the open tab in FastPdf. Always with marker_ink.
    pub marker: u32,
    /// Text.
    pub ink: u32,
    /// Text that explains.
    pub muted: u32,
    /// Text on marker.
    pub marker_ink: u32,
    /// What can be used now: links, focus, the main button.
    pub accent: u32,
    /// The main button under the pointer.
    pub accent_hover: u32,
    /// The main button while it is held down.
    pub accent_pressed: u32,
    /// Text on accent.
    pub accent_ink: u32,
    /// It worked.
    pub good: u32,
    /// Look here first.
    pub warning: u32,
    /// It failed, or something would be lost.
    pub problem: u32,
    /// The button for something dangerous under the pointer.
    pub problem_hover: u32,
    /// The button for something dangerous while it is held down.
    pub problem_pressed: u32,
    /// Text on problem.
    pub problem_ink: u32,
    /// Between areas; decoration only.
    pub line: u32,
    /// Around things that can be used, such as input boxes; also text and signs that cannot be used now. Not on hover, pressed or selected.
    pub edge: u32,
}

pub const LIGHT: Palette = Palette {
    back: 0xE6ECF0,
    pane: 0xFBFCFD,
    head: 0xF1F5F7,
    hover: 0xEAF0F3,
    pressed: 0xD9E2E8,
    selected: 0xD3E9EA,
    selection: 0xB3DADD,
    marker: 0xFFDC4A,
    ink: 0x18252F,
    muted: 0x52626E,
    marker_ink: 0x18252F,
    accent: 0x0A6C74,
    accent_hover: 0x085B62,
    accent_pressed: 0x064A50,
    accent_ink: 0xFFFFFF,
    good: 0x1B7043,
    warning: 0x8F4D00,
    problem: 0xB3261E,
    problem_hover: 0x9C2019,
    problem_pressed: 0x851A14,
    problem_ink: 0xFFFFFF,
    line: 0xD5DEE5,
    edge: 0x738594,
};

pub const DARK: Palette = Palette {
    back: 0x152029,
    pane: 0x1D2A34,
    head: 0x22313C,
    hover: 0x263742,
    pressed: 0x2F424F,
    selected: 0x234852,
    selection: 0x2C5F6B,
    marker: 0xFFDC4A,
    ink: 0xE4ECF1,
    muted: 0xA2B4C1,
    marker_ink: 0x18252F,
    accent: 0x4FC0C6,
    accent_hover: 0x6ACDD2,
    accent_pressed: 0x3FABB1,
    accent_ink: 0x10242B,
    good: 0x6CCB95,
    warning: 0xF0AE55,
    problem: 0xFFA399,
    problem_hover: 0xFFB5AD,
    problem_pressed: 0xF08C82,
    problem_ink: 0x2B0B0D,
    line: 0x2D3D49,
    edge: 0x6F8697,
};

/// Letters and Traditional Chinese.
pub const FONT_MAIN: &str = "Segoe UI, Microsoft JhengHei UI";
/// For a whole text in which the first one misses a character.
pub const FONT_OTHER: &str = "Segoe UI, Microsoft YaHei UI";
/// Paths, code, numbers in columns.
pub const FONT_CODE: &str = "Cascadia Mono, Consolas, Microsoft JhengHei UI";

/// Text.
pub const TEXT: f32 = 13.0;
/// Explanations. Nothing is smaller.
pub const SMALL: f32 = 12.0;
/// Headings.
pub const TITLE: f32 = 16.0;
/// The one heading of a window.
pub const LARGE: f32 = 22.0;
/// Between things that belong together. All other distances are multiples of it.
pub const GAP: f32 = 4.0;
/// Height of a row in a list.
pub const ROW: f32 = 28.0;
/// Height of a button or an input box.
pub const CONTROL: f32 = 32.0;
/// Round corners.
pub const CORNER: f32 = 6.0;
/// Width of the frame around what has the keyboard.
pub const FOCUS: f32 = 2.0;

/// The list of all commands.
pub const KEY_COMMANDS: &str = "Ctrl+Shift+P";
/// Find.
pub const KEY_FIND: &str = "Ctrl+F";
/// Close the tab.
pub const KEY_CLOSE_TAB: &str = "Ctrl+W";
/// The next tab.
pub const KEY_NEXT_TAB: &str = "Ctrl+Tab";
/// The tab before.
pub const KEY_PREVIOUS_TAB: &str = "Ctrl+Shift+Tab";
/// Open the tab closed last.
pub const KEY_REOPEN_TAB: &str = "Ctrl+Shift+T";
/// Undo.
pub const KEY_UNDO: &str = "Ctrl+Z";
/// Settings.
pub const KEY_SETTINGS: &str = "Ctrl+,";
/// The only key for all of Windows. FastHub has it, or FastFiles without FastHub.
pub const KEY_SEARCH_EVERYWHERE: &str = "Ctrl+Alt+Space";
