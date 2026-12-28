// Made by look/make.py from look/look.json. Do not edit by hand.
namespace Fast.Look;

/// <summary>Every color by what it is for, as 0xRRGGBB.</summary>
/// <param name="Back">Behind everything.</param>
/// <param name="Pane">Behind content: lists, texts, cards.</param>
/// <param name="Head">Behind bars and headings of columns.</param>
/// <param name="Hover">Under the pointer.</param>
/// <param name="Pressed">While a button is held down.</param>
/// <param name="Selected">A selected row.</param>
/// <param name="Selection">Selected text. Only ink on it.</param>
/// <param name="Marker">Behind a hit, and for the open tab in FastPdf. Always with marker_ink.</param>
/// <param name="Ink">Text.</param>
/// <param name="Muted">Text that explains.</param>
/// <param name="MarkerInk">Text on marker.</param>
/// <param name="Accent">What can be used now: links, focus, the main button.</param>
/// <param name="AccentHover">The main button under the pointer.</param>
/// <param name="AccentPressed">The main button while it is held down.</param>
/// <param name="AccentInk">Text on accent.</param>
/// <param name="Good">It worked.</param>
/// <param name="Warning">Look here first.</param>
/// <param name="Problem">It failed, or something would be lost.</param>
/// <param name="ProblemHover">The button for something dangerous under the pointer.</param>
/// <param name="ProblemPressed">The button for something dangerous while it is held down.</param>
/// <param name="ProblemInk">Text on problem.</param>
/// <param name="Line">Between areas; decoration only.</param>
/// <param name="Edge">Around things that can be used, such as input boxes; also text and signs that cannot be used now. Not on hover, pressed or selected.</param>
public sealed record Palette(uint Back, uint Pane, uint Head, uint Hover, uint Pressed, uint Selected, uint Selection, uint Marker, uint Ink, uint Muted, uint MarkerInk, uint Accent, uint AccentHover, uint AccentPressed, uint AccentInk, uint Good, uint Warning, uint Problem, uint ProblemHover, uint ProblemPressed, uint ProblemInk, uint Line, uint Edge)
{
    public static readonly Palette Light = new(0xE6ECF0, 0xFBFCFD, 0xF1F5F7, 0xEAF0F3, 0xD9E2E8, 0xD3E9EA, 0xB3DADD, 0xFFDC4A, 0x18252F, 0x52626E, 0x18252F, 0x0A6C74, 0x085B62, 0x064A50, 0xFFFFFF, 0x1B7043, 0x8F4D00, 0xB3261E, 0x9C2019, 0x851A14, 0xFFFFFF, 0xD5DEE5, 0x738594);
    public static readonly Palette Dark = new(0x152029, 0x1D2A34, 0x22313C, 0x263742, 0x2F424F, 0x234852, 0x2C5F6B, 0xFFDC4A, 0xE4ECF1, 0xA2B4C1, 0x18252F, 0x4FC0C6, 0x6ACDD2, 0x3FABB1, 0x10242B, 0x6CCB95, 0xF0AE55, 0xFFA399, 0xFFB5AD, 0xF08C82, 0x2B0B0D, 0x2D3D49, 0x6F8697);
}

/// <summary>Fonts, sizes and the keys that all tools share.</summary>
public static class Shared
{
    /// <summary>Letters and Traditional Chinese.</summary>
    public const string FontMain = "Segoe UI, Microsoft JhengHei UI";
    /// <summary>For a whole text in which the first one misses a character.</summary>
    public const string FontOther = "Segoe UI, Microsoft YaHei UI";
    /// <summary>Paths, code, numbers in columns.</summary>
    public const string FontCode = "Cascadia Mono, Consolas, Microsoft JhengHei UI";
    /// <summary>Text.</summary>
    public const double Text = 13;
    /// <summary>Explanations. Nothing is smaller.</summary>
    public const double Small = 12;
    /// <summary>Headings.</summary>
    public const double Title = 16;
    /// <summary>The one heading of a window.</summary>
    public const double Large = 22;
    /// <summary>Between things that belong together. All other distances are multiples of it.</summary>
    public const double Gap = 4;
    /// <summary>Height of a row in a list.</summary>
    public const double Row = 28;
    /// <summary>Height of a button or an input box.</summary>
    public const double Control = 32;
    /// <summary>Round corners.</summary>
    public const double Corner = 6;
    /// <summary>Width of the frame around what has the keyboard.</summary>
    public const double Focus = 2;
    /// <summary>The list of all commands.</summary>
    public const string KeyCommands = "Ctrl+Shift+P";
    /// <summary>Find.</summary>
    public const string KeyFind = "Ctrl+F";
    /// <summary>Close the tab.</summary>
    public const string KeyCloseTab = "Ctrl+W";
    /// <summary>The next tab.</summary>
    public const string KeyNextTab = "Ctrl+Tab";
    /// <summary>The tab before.</summary>
    public const string KeyPreviousTab = "Ctrl+Shift+Tab";
    /// <summary>Open the tab closed last.</summary>
    public const string KeyReopenTab = "Ctrl+Shift+T";
    /// <summary>Undo.</summary>
    public const string KeyUndo = "Ctrl+Z";
    /// <summary>Settings.</summary>
    public const string KeySettings = "Ctrl+,";
    /// <summary>The only key for all of Windows. FastHub has it, or FastFiles without FastHub.</summary>
    public const string KeySearchEverywhere = "Ctrl+Alt+Space";
}
