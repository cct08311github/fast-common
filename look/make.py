"""Writes the constants for Rust and C# from look.json. With --check it only says whether they are up to date."""
import json
import pathlib
import re
import sys
import unicodedata
from xml.sax.saxutils import escape

HERE = pathlib.Path(__file__).parent
NOTE = "Made by look/make.py from look/look.json. Do not edit by hand."


def luminance(color):
    parts = [int(color[i:i + 2], 16) / 255 for i in (0, 2, 4)]
    red, green, blue = (p / 12.92 if p <= 0.04045 else ((p + 0.055) / 1.055) ** 2.4 for p in parts)
    return 0.2126 * red + 0.7152 * green + 0.0722 * blue


def contrast(a, b):
    """From 1 to 21, as WCAG 2 defines it."""
    low, high = sorted((luminance(a), luminance(b)))
    return (high + 0.05) / (low + 0.05)


def plain(text):
    """Texts go as they are between quotes and into comments of one line."""
    return type(text) is str and text != "" and not any(c in '"\\' or unicodedata.category(c) in ("Cc", "Cf", "Cs", "Zl", "Zp") for c in text)


def malformed(look):
    for group in ("colors", "fonts", "sizes", "keys"):
        for name, (*values, text) in look[group].items():
            if not re.fullmatch("[a-z][a-z0-9_]*", name):
                yield f"{name!r} is not a name"
            if not all(map(plain, [text] + (values if group in ("fonts", "keys") else []))):
                yield f"{name!r} has a quote, a backslash, a control, format or surrogate character, or no text"
    for name, (light, dark, _) in look["colors"].items():
        if not all(re.fullmatch("[0-9A-F]{6}", color) for color in (light, dark)):
            yield f"{name} is not two colors of six hex digits"
    for name, (size, _) in look["sizes"].items():
        if type(size) is not int:
            yield f"{name} is not a whole number"
    for pairs in look["contrast"].values():
        for front, backs in pairs:
            for name in (front, *backs):
                if name not in look["colors"]:
                    yield f"contrast names {name!r}, which is no color"


def too_weak(look):
    colors = look["colors"]
    for least, pairs in look["contrast"].items():
        for front, backs in pairs:
            for back in backs:
                for theme, name in enumerate(("light", "dark")):
                    found = contrast(colors[front][theme], colors[back][theme])
                    if found < float(least):
                        yield f"{name}: {front} on {back} is {found:.2f}, wanted {least}"


def rust(look):
    fields = "\n".join(f"    /// {text}.\n    pub {name}: u32," for name, (_, _, text) in look["colors"].items())
    themes = "\n\n".join(
        f"pub const {theme.upper()}: Palette = Palette {{\n"
        + "\n".join(f"    {name}: 0x{values[i]}," for name, values in look["colors"].items()) + "\n};"
        for i, theme in enumerate(("light", "dark")))
    fonts = "\n".join(f'/// {text}.\npub const FONT_{n.upper()}: &str = "{v}";' for n, (v, text) in look["fonts"].items())
    sizes = "\n".join(f"/// {text}.\npub const {n.upper()}: f32 = {v}.0;" for n, (v, text) in look["sizes"].items())
    keys = "\n".join(f'/// {text}.\npub const KEY_{n.upper()}: &str = "{v}";' for n, (v, text) in look["keys"].items())
    return f"""//! How the Fast tools look and which keys they share.
//! {NOTE}
#![cfg_attr(rustfmt, rustfmt_skip)]

/// Every color by what it is for, as 0xRRGGBB.
pub struct Palette {{
{fields}
}}

{themes}

{fonts}

{sizes}

{keys}
"""


def pascal(name):
    return "".join(part.capitalize() for part in name.split("_"))


def csharp(look):
    def constants(kind, prefix, values, write):
        return "\n".join(f"    /// <summary>{escape(text)}.</summary>\n    public const {kind} {prefix}{pascal(n)} = {write(v)};" for n, (v, text) in values.items())

    fields = ", ".join(f"uint {pascal(name)}" for name in look["colors"])
    about = "\n".join(f'/// <param name="{pascal(name)}">{escape(text)}.</param>' for name, (_, _, text) in look["colors"].items())
    themes = "\n".join(
        f"    public static readonly Palette {theme} = new({', '.join('0x' + v[i] for v in look['colors'].values())});"
        for i, theme in enumerate(("Light", "Dark")))
    text = '"{}"'.format
    return f"""// {NOTE}
namespace Fast.Look;

/// <summary>Every color by what it is for, as 0xRRGGBB.</summary>
{about}
public sealed record Palette({fields})
{{
{themes}
}}

/// <summary>Fonts, sizes and the keys that all tools share.</summary>
public static class Shared
{{
{constants("string", "Font", look["fonts"], text)}
{constants("double", "", look["sizes"], str)}
{constants("string", "Key", look["keys"], text)}
}}
"""


def main():
    look = json.loads((HERE / "look.json").read_text("utf-8"))
    problems = list(malformed(look))
    if problems:
        print("\n".join(problems))
        return 1
    problems = list(too_weak(look))
    if problems and "--check" not in sys.argv:
        print("\n".join(problems))
        return 1
    for file, text in ((HERE / "rust/src/lib.rs", rust(look)), (HERE / "csharp/Look.cs", csharp(look))):
        if "--check" not in sys.argv:
            file.write_text(text, "utf-8", newline="\n")
        elif file.read_text("utf-8") != text:
            problems.append(f"{file.relative_to(HERE)} is not up to date")
    print("\n".join(problems) or "fine")
    return 1 if problems else 0


sys.exit(main())
