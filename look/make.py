"""Writes the constants for Rust and C# from look.json. With --check it only says whether they are up to date."""
import json
import pathlib
import re
import sys
import unicodedata
from collections import Counter
from xml.sax.saxutils import escape

HERE = pathlib.Path(__file__).parent
NOTE = "Made by look/make.py from look/look.json. Do not edit by hand."
# A name is refused when it is a keyword of either language, also where the made identifier would differ from it.
KEYWORDS = frozenset("""
    abstract as async await base become bool box break byte case catch char checked class const continue crate decimal
    default delegate do double dyn else enum event explicit extern false final finally fixed float fn for foreach gen goto
    if impl implicit in int interface internal is let lock long loop macro match mod move mut namespace new null object
    operator out override params priv private protected pub public readonly ref return sbyte sealed self short sizeof
    stackalloc static string struct super switch this throw trait true try type typeof uint ulong unchecked unsafe
    unsized ushort use using virtual void volatile where while yield""".split())
# The members of object in C#. A made member by one of these names would hide it, which the build refuses (not for Finalize).
OBJECT = ("Equals", "Finalize", "GetHashCode", "GetType", "MemberwiseClone", "ReferenceEquals", "ToString")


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
    return type(text) is str and text.strip() != "" and not any(c in '"\\' or unicodedata.category(c) in ("Cc", "Cf", "Cs", "Zl", "Zp") for c in text)


def once(pairs):
    """Of a key that stands twice only the last would count, and what stood before it would not be checked."""
    found = {}
    for key, value in pairs:
        if key in found:
            raise SystemExit(f"look.json has the key {key!r} twice")
        found[key] = value
    return found


def malformed(look):
    lengths = {"colors": 3, "fonts": 2, "sizes": 2, "keys": 2}
    groups = (*lengths, "contrast", "no_contrast")
    if type(look) is not dict:
        yield "look.json is not an object"
        return
    wrong = [f"the group {group!r} is missing" for group in groups if group not in look]
    wrong += [f"{group!r} is not a known group" for group in look if group not in groups]
    wrong += [f"{group} is not an object" for group in groups if group in look and type(look[group]) is not dict]
    if wrong:
        yield from wrong
        return
    for group, length in lengths.items():
        for name, entry in look[group].items():
            if not re.fullmatch("[a-z][a-z0-9_]*", name):
                yield f"{name!r} is not a name"
            if name in KEYWORDS:
                yield f"{name!r} is a keyword of Rust or C#"
            if type(entry) is not list or len(entry) != length:
                yield f"{name!r} is not a list of {length}"
                continue
            *values, text = entry
            if not all(map(plain, [text] + (values if group in ("fonts", "keys") else []))):
                yield f"{name!r} has a quote, a backslash, a control, format or surrogate character, or no text"
            if group == "colors" and not all(type(color) is str and re.fullmatch("[0-9A-F]{6}", color) for color in values):
                yield f"{name} is not two colors of six hex digits"
            if group == "sizes" and not (type(values[0]) is int and 1 <= values[0] <= 1000):
                yield f"{name} is not a whole number from 1 to 1000"
    # Nothing to compare would pass the check of the contrast.
    if not look["contrast"]:
        yield "contrast is empty"
    for least, pairs in look["contrast"].items():
        if not re.fullmatch(r"[0-9]+(\.[0-9]+)?", least) or not 1 <= float(least) <= 21:
            yield f"contrast {least!r} is not a ratio from 1 to 21"
        if type(pairs) is not list:
            yield f"contrast {least!r} is not a list"
            continue
        if not pairs:
            yield f"contrast {least!r} is empty"
        for pair in pairs:
            if type(pair) is not list or len(pair) != 2 or type(pair[1]) is not list or not pair[1]:
                yield f"contrast {least!r} has {pair!r}, which is no color with a list of colors"
                continue
            for name in (pair[0], *pair[1]):
                if type(name) is not str or name not in look["colors"]:
                    yield f"contrast names {name!r}, which is no color"
    for name, why in look["no_contrast"].items():
        if name not in look["colors"]:
            yield f"no_contrast names {name!r}, which is no color"
        if not plain(why):
            yield f"no_contrast {name!r} does not say why"


def incomplete(look):
    """For a look.json of the right shape: names that would meet in the made files and colors that nothing compares."""
    colors, fonts, sizes, keys = (look[group] for group in ("colors", "fonts", "sizes", "keys"))
    # Each list begins with what the made file has in that place without being asked.
    places = {
        "the constants of Rust": ["LIGHT", "DARK", *(f"FONT_{n.upper()}" for n in fonts),
                                  *(n.upper() for n in sizes), *(f"KEY_{n.upper()}" for n in keys)],
        "Palette of C#": ["Palette", "Light", "Dark", "Clone", "Deconstruct", "EqualityContract", "PrintMembers",
                          *OBJECT, *map(pascal, colors)],
        "Shared of C#": ["Shared", *OBJECT, *(f"Font{pascal(n)}" for n in fonts), *map(pascal, sizes),
                         *(f"Key{pascal(n)}" for n in keys)],
    }
    for place, names in places.items():
        for name, count in Counter(names).items():
            if count > 1:
                yield f"{name} would stand twice in {place}"
    taken = {}
    for name, (key, _) in keys.items():
        if (other := taken.setdefault(key.casefold(), name)) != name:
            yield f"{other!r} and {name!r} have the same key {key}"
    compared = {name for pairs in look["contrast"].values() for front, backs in pairs for name in (front, *backs)}
    for name in colors:
        if name not in compared and name not in look["no_contrast"]:
            yield f"{name} is in no contrast pair and not in no_contrast"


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
    # A message may quote what the console cannot write.
    sys.stdout.reconfigure(errors="backslashreplace")
    # A mistyped --check must not write the files.
    if sys.argv[1:] not in ([], ["--check"]):
        print(f"make.py takes --check or nothing, not {' '.join(sys.argv[1:])!r}")
        return 1
    check = sys.argv[1:] == ["--check"]
    try:
        look = json.loads((HERE / "look.json").read_text("utf-8"), object_pairs_hook=once)
    except (OSError, ValueError) as error:
        print(f"look.json cannot be read: {error}")
        return 1
    problems = list(malformed(look)) or list(incomplete(look))
    if problems:
        print("\n".join(problems))
        return 1
    problems = list(too_weak(look))
    if problems and not check:
        print("\n".join(problems))
        return 1
    for file, text in ((HERE / "rust/src/lib.rs", rust(look)), (HERE / "csharp/Look.cs", csharp(look))):
        try:
            if not check:
                file.write_text(text, "utf-8", newline="\n")
            elif file.read_text("utf-8") != text:
                problems.append(f"{file.relative_to(HERE)} is not up to date")
        except (OSError, UnicodeDecodeError) as error:
            problems.append(f"{file.relative_to(HERE)} cannot be {'read' if check else 'written'}: {error}")
    print("\n".join(problems) or "fine")
    return 1 if problems else 0


sys.exit(main())
