"""Each test copies this folder, changes look.json and really runs make.py."""

import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORK = HERE.parent / "artifacts" / "look-make"
MADE = ("rust/src/lib.rs", "csharp/Look.cs")


def setUpModule():
    # A folder for this run alone, so that two runs at the same time do not meet.
    global RUN
    WORK.mkdir(parents=True, exist_ok=True)
    RUN = Path(tempfile.mkdtemp(dir=WORK))


def tearDownModule():
    shutil.rmtree(RUN, ignore_errors=True)


class Make(unittest.TestCase):
    def setUp(self):
        self.place = RUN / self.id().rsplit(".", 1)[-1]
        shutil.rmtree(self.place, ignore_errors=True)
        shutil.copytree(HERE, self.place, ignore=shutil.ignore_patterns("__pycache__", "target", "bin", "obj"))

    def change(self, change):
        file = self.place / "look.json"
        look = json.loads(file.read_text("utf-8"))
        change(look)
        # Escaped, so that half of a surrogate pair can be written too.
        file.write_text(json.dumps(look), "utf-8")

    def make(self, *options):
        return subprocess.run([sys.executable, "make.py", *options], cwd=self.place, capture_output=True, text=True, timeout=60)

    def refuses(self, message, *options):
        done = self.make(*options)
        self.assertEqual(done.returncode, 1, done.stderr)
        self.assertIn(message, done.stdout)
        self.assertNotIn("Traceback", done.stderr)

    def made(self):
        return [(self.place / name).read_bytes() for name in MADE]

    def test_unchanged(self):
        self.assertEqual(self.make("--check").returncode, 0)

    def fails_the_check(self, change, message):
        before = self.made()
        self.change(change)
        self.refuses(message, "--check")
        self.assertEqual(self.made(), before)

    def test_check_of_files_that_were_not_made_again(self):
        self.fails_the_check(lambda look: look["colors"]["ink"].__setitem__(2, "Other words"),
                             f"{Path(MADE[0])} is not up to date")

    def test_check_of_weak_contrast(self):
        self.fails_the_check(lambda look: look["colors"]["ink"].__setitem__(0, look["colors"]["back"][0]),
                             "light: ink on back is 1.00, wanted")

    def malformed(self, change, message):
        before = self.made()
        self.change(change)
        self.refuses(message)
        self.assertEqual(self.made(), before)

    def test_name_of_another_shape(self):
        self.malformed(lambda look: look["sizes"].__setitem__("Wide", [1, "Wide"]), "'Wide' is not a name")

    def test_color_of_five_digits(self):
        self.malformed(lambda look: look["colors"]["ink"].__setitem__(0, "12345"),
                       "ink is not two colors of six hex digits")

    def test_size_that_is_no_whole_number(self):
        self.malformed(lambda look: look["sizes"]["text"].__setitem__(0, 1.5), "text is not a whole number")

    def test_weak_contrast_writes_nothing(self):
        before = self.made()
        self.change(lambda look: look["colors"]["ink"].__setitem__(0, look["colors"]["back"][0]))
        self.refuses("light: ink on back is 1.00, wanted")
        self.assertEqual(self.made(), before)

    def refused(self, text):
        before = self.made()
        self.change(lambda look: look["colors"]["ink"].__setitem__(2, text))
        self.refuses("'ink' has a quote, a backslash, a control, format or surrogate character, or no text")
        self.assertEqual(self.made(), before)

    def test_quote(self):
        self.refused('a "b"')

    def test_backslash(self):
        self.refused("a \\ b")

    def test_line_break(self):
        self.refused("a\nb")

    def test_empty_text(self):
        self.refused("")

    def test_format_character(self):
        self.refused("a \u202e b")

    def test_half_of_a_surrogate_pair(self):
        self.refused("a \ud800 b")

    def test_empty_value(self):
        before = self.made()
        first = next(iter(json.loads((self.place / "look.json").read_text("utf-8"))["keys"]))
        self.change(lambda look: look["keys"][first].__setitem__(0, ""))
        self.refuses(f"{first!r} has a quote, a backslash, a control, format or surrogate character, or no text")
        self.assertEqual(self.made(), before)

    def test_contrast_with_an_unknown_color(self):
        before = self.made()
        for place in (0, 1):
            with self.subTest(place):
                def change(look):
                    pair = next(iter(look["contrast"].values()))[0]
                    pair[place] = "no_such" if place == 0 else ["no_such"]

                shutil.copy(HERE / "look.json", self.place)
                self.change(change)
                self.refuses("'no_such', which is no color")
                self.assertEqual(self.made(), before)

    def test_key_that_stands_twice(self):
        # In the text itself, at the top and deeper in: read as JSON the first of the two would be gone.
        for key, before, added in (("sizes", '"colors": {', '"sizes": {}, '),
                                   ("ink", '"ink": [', '"ink": ["000000", "000000", "Text"], ')):
            with self.subTest(key):
                shutil.copy(HERE / "look.json", self.place)
                file = self.place / "look.json"
                text = file.read_text("utf-8")
                self.assertEqual(text.count(before), 1)
                file.write_text(text.replace(before, added + before), "utf-8")
                made = self.made()
                done = self.make()
                self.assertEqual(done.returncode, 1, done.stderr)
                self.assertIn(f"look.json has the key {key!r} twice", done.stderr)
                self.assertNotIn("Traceback", done.stderr)
                self.assertEqual(self.made(), made)

    def test_values_of_another_shape(self):
        def put(group, name, value):
            return lambda look: look[group].__setitem__(name, value)

        def least(value, pairs):
            return lambda look: look["contrast"].__setitem__(value, pairs)

        not_colors = "ink is not two colors of six hex digits"
        for change, message in (
                (lambda look: look["colors"]["ink"].__setitem__(0, 123456), not_colors),
                (lambda look: look["colors"]["ink"].__setitem__(1, None), not_colors),
                (put("colors", "ink", "abc"), "'ink' is not a list of 3"),
                (put("colors", "ink", ["000000", "Text"]), "'ink' is not a list of 3"),
                (put("fonts", "main", 1), "'main' is not a list of 2"),
                (put("sizes", "text", [13]), "'text' is not a list of 2"),
                (put("keys", "find", ["Ctrl+F", "Find", "Find"]), "'find' is not a list of 2"),
                (put("sizes", "text", ["13", "Text"]), "text is not a whole number"),
                (put("sizes", "text", [True, "Text"]), "text is not a whole number"),
                (put("sizes", "text", [[13], "Text"]), "text is not a whole number"),
                (least("3", [[["edge"], ["back"]]]), "contrast names ['edge'], which is no color"),
                (least("3", [["edge", [{}]]]), "contrast names {}, which is no color"),
                (least("3", [["edge", "back"]]), "which is no color with a list of colors"),
                (least("3", [["edge"]]), "which is no color with a list of colors"),
                (least("3", [1]), "which is no color with a list of colors"),
                (least("3", 1), "contrast '3' is not a list"),
                (least("high", []), "contrast 'high' is not a ratio from 1 to 21"),
                (least("nan", []), "contrast 'nan' is not a ratio from 1 to 21"),
                (least("22", []), "contrast '22' is not a ratio from 1 to 21"),
                (lambda look: look["contrast"].clear(), "contrast is empty"),
                (least("3", []), "contrast '3' is empty"),
                (least("3", [["edge", []]]), "which is no color with a list of colors")):
            with self.subTest(message):
                shutil.copy(HERE / "look.json", self.place)
                self.malformed(change, message)

    def test_groups_of_another_shape(self):
        def without(group):
            return lambda look: look.pop(group)

        def put(group, value):
            return lambda look: look.__setitem__(group, value)

        changes = [(without(group), f"the group {group!r} is missing") for group in ("colors", "contrast", "no_contrast", "fonts", "sizes", "keys")]
        changes += [(put(group, []), f"{group} is not an object") for group in ("colors", "contrast", "no_contrast", "fonts", "sizes", "keys")]
        changes.append((put("shadows", {}), "'shadows' is not a known group"))
        for change, message in changes:
            with self.subTest(message):
                shutil.copy(HERE / "look.json", self.place)
                self.malformed(change, message)

    def test_file_that_is_no_object(self):
        made = self.made()
        for text in ("[]", "1", "null"):
            with self.subTest(text):
                (self.place / "look.json").write_text(text, "utf-8")
                self.refuses("look.json is not an object")
                self.assertEqual(self.made(), made)

    def test_argument_that_is_not_known(self):
        # With a change that would be written.
        self.change(lambda look: look["colors"]["ink"].__setitem__(2, "Other words"))
        before = self.made()
        for options in (("--chek",), ("-check",), ("--check=1",), ("--check", "x"), ("--check", "--check"), ("",)):
            with self.subTest(options):
                self.refuses("make.py takes --check or nothing", *options)
                self.assertEqual(self.made(), before)

    def test_size_out_of_range(self):
        for value in (0, -1, 1001, 10**30):
            with self.subTest(value):
                self.refused_whole(lambda look: look["sizes"]["text"].__setitem__(0, value),
                                   "text is not a whole number from 1 to 1000")

    def test_sizes_at_the_ends_of_the_range(self):
        def change(look):
            look["sizes"]["text"][0], look["sizes"]["small"][0] = 1, 1000

        self.change(change)
        done = self.make()
        self.assertEqual((done.returncode, done.stdout), (0, "fine\n"), done.stderr)
        # Both made files have it.
        self.assertEqual(self.make("--check").returncode, 0)

    def test_text_of_blanks_alone(self):
        self.refused("   ")

    def test_key_of_two_names(self):
        for key in ("Ctrl+F", "ctrl+f"):
            with self.subTest(key):
                self.refused_whole(lambda look: look["keys"]["undo"].__setitem__(0, key),
                                   f"'find' and 'undo' have the same key {key}")

    def test_explaining_text_on_a_pressed_button(self):
        self.fails_the_check(lambda look: look["colors"]["pressed"].__setitem__(0, look["colors"]["muted"][0]),
                             "light: muted on pressed is 1.00, wanted")

    def test_look_that_cannot_be_read(self):
        made = self.made()
        for content in (b"{", b"\xff", None):
            with self.subTest(content):
                file = self.place / "look.json"
                file.unlink(missing_ok=True)
                if content is not None:
                    file.write_bytes(content)
                self.refuses("look.json cannot be read: ")
                self.assertEqual(self.made(), made)

    def test_made_file_that_cannot_be_read(self):
        (self.place / MADE[0]).write_bytes(b"\xff")
        self.refuses(f"{Path(MADE[0])} cannot be read: ", "--check")
        (self.place / MADE[0]).unlink()
        self.refuses(f"{Path(MADE[0])} cannot be read: ", "--check")

    def test_name_that_C_sharp_gives_every_type(self):
        color = ["000000", "000000", "x"]
        members = ("equals", "finalize", "get_hash_code", "get_type", "memberwise_clone", "reference_equals", "to_string")
        cases = [("colors", name, color, "Palette") for name in
                 (*members, "clone", "deconstruct", "equality_contract", "print_members", "palette")]
        cases += [("sizes", name, [1, "x"], "Shared") for name in (*members, "shared")]
        for group, name, value, type_name in cases:
            made = "".join(part.capitalize() for part in name.split("_"))
            with self.subTest(name, group=group):
                self.refused_whole(lambda look: look[group].__setitem__(name, value),
                                   f"{made} would stand twice in {type_name} of C#")

    def refused_whole(self, change, message):
        shutil.copy(HERE / "look.json", self.place)
        self.malformed(change, message)

    def test_keyword_as_a_name(self):
        for group, name, value in (("colors", "type", ["000000", "000000", "x"]), ("sizes", "loop", [1, "x"]),
                                   ("fonts", "string", ["x", "x"]), ("keys", "lock", ["x", "x"])):
            with self.subTest(name):
                self.refused_whole(lambda look: look[group].__setitem__(name, value), f"{name!r} is a keyword of Rust or C#")

    def test_names_that_meet_in_a_made_file(self):
        color = ["000000", "000000", "x"]
        for group, name, value, message in (
                ("sizes", "font_main", [1, "x"], "FONT_MAIN would stand twice in the constants of Rust"),
                ("sizes", "key_find", [1, "x"], "KeyFind would stand twice in Shared of C#"),
                ("sizes", "light", [1, "x"], "LIGHT would stand twice in the constants of Rust"),
                ("sizes", "shared", [1, "x"], "Shared would stand twice in Shared of C#"),
                ("sizes", "text_", [1, "x"], "Text would stand twice in Shared of C#"),
                ("colors", "marker__ink", color, "MarkerInk would stand twice in Palette of C#"),
                ("colors", "light", color, "Light would stand twice in Palette of C#"),
                ("colors", "equals", color, "Equals would stand twice in Palette of C#")):
            with self.subTest(name, group=group):
                self.refused_whole(lambda look: look[group].__setitem__(name, value), message)

    def test_color_that_nothing_compares(self):
        self.refused_whole(lambda look: look["colors"].__setitem__("spare", ["000000", "000000", "x"]),
                           "spare is in no contrast pair and not in no_contrast")
        self.refused_whole(lambda look: look["no_contrast"].clear(), "line is in no contrast pair and not in no_contrast")

    def test_no_contrast_of_another_shape(self):
        for name, why, message in (("no_such", "x", "no_contrast names 'no_such', which is no color"),
                                   ("line", "", "no_contrast 'line' does not say why"),
                                   ("line", 1, "no_contrast 'line' does not say why")):
            with self.subTest(message):
                self.refused_whole(lambda look: look["no_contrast"].__setitem__(name, why), message)

    def test_message_that_the_console_cannot_write(self):
        # A console that knows ASCII alone, and a name that is written out without quotes.
        self.change(lambda look: look["colors"].__setitem__("\u00e9\ud800", ["1", "1", "x"]))
        done = subprocess.run([sys.executable, "make.py"], cwd=self.place, capture_output=True, text=True, timeout=60,
                              env={**os.environ, "PYTHONIOENCODING": "ascii"})
        self.assertEqual(done.returncode, 1, done.stderr)
        self.assertNotIn("Traceback", done.stderr)
        self.assertIn("\\xe9\\ud800 is not two colors", done.stdout)

    def test_signs_of_xml_are_escaped(self):
        def change(look):
            look["colors"]["ink"][2] = look["sizes"]["text"][1] = "a < b & c"

        self.change(change)
        self.assertEqual(self.make().returncode, 0)
        self.assertEqual(self.make("--check").returncode, 0)
        code = (self.place / "csharp/Look.cs").read_text("utf-8")
        self.assertIn('<param name="Ink">a &lt; b &amp; c.</param>', code)
        self.assertIn("<summary>a &lt; b &amp; c.</summary>", code)


if __name__ == "__main__":
    unittest.main()
