"""Each test copies this folder, changes look.json and really runs make.py."""

import json
import shutil
import subprocess
import sys
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORK = HERE.parent / "artifacts" / "look-make"
MADE = ("rust/src/lib.rs", "csharp/Look.cs")


class Make(unittest.TestCase):
    def setUp(self):
        self.place = WORK / self.id().rsplit(".", 1)[-1]
        shutil.rmtree(self.place, ignore_errors=True)
        shutil.copytree(HERE, self.place, ignore=shutil.ignore_patterns("__pycache__", "target", "bin", "obj"))

    def change(self, change):
        file = self.place / "look.json"
        look = json.loads(file.read_text("utf-8"))
        change(look)
        # Escaped, so that half of a surrogate pair can be written too.
        file.write_text(json.dumps(look), "utf-8")

    def make(self, *options):
        return subprocess.run([sys.executable, "make.py", *options], cwd=self.place, capture_output=True, text=True)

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
                done = subprocess.run([sys.executable, "make.py"], cwd=self.place, capture_output=True, text=True)
                self.assertEqual(done.returncode, 1, done.stderr)
                self.assertIn("'no_such', which is no color", done.stdout)
                self.assertNotIn("Traceback", done.stderr)
                self.assertEqual(self.made(), before)

    def test_signs_of_xml_are_escaped(self):
        def change(look):
            look["colors"]["ink"][2] = look["sizes"]["text"][1] = "a < b & c"

        self.change(change)
        self.assertEqual(self.make().returncode, 0)
        code = (self.place / "csharp/Look.cs").read_text("utf-8")
        self.assertIn('<param name="Ink">a &lt; b &amp; c.</param>', code)
        self.assertIn("<summary>a &lt; b &amp; c.</summary>", code)


if __name__ == "__main__":
    unittest.main()
