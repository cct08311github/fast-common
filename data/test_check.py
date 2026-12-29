"""Each test copies this folder, changes one thing and really runs the check."""

import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parent
WORK = HERE.parent / "artifacts" / "data-check"
# The first class with more than two units.
CLASS = "0021 FE15 FE57 FF01"


def setUpModule():
    # A folder for this run alone, so that two runs at the same time do not meet.
    global RUN
    WORK.mkdir(parents=True, exist_ok=True)
    RUN = Path(tempfile.mkdtemp(dir=WORK))


def tearDownModule():
    shutil.rmtree(RUN, ignore_errors=True)


class Check(unittest.TestCase):
    def setUp(self):
        self.place = RUN / self.id().rsplit(".", 1)[-1]
        shutil.rmtree(self.place, ignore_errors=True)
        shutil.copytree(HERE, self.place, ignore=shutil.ignore_patterns("__pycache__"))

    def check(self, *options):
        try:
            # A message quotes texts that the code page of the console may not know.
            done = subprocess.run([sys.executable, *options, "check.py"], cwd=self.place, capture_output=True,
                                  encoding="utf-8", env={**os.environ, "PYTHONIOENCODING": "utf-8"}, timeout=60)
        except subprocess.TimeoutExpired as late:
            self.fail(f"check.py did not end: {late.stderr!r}")
        return done.returncode, done.stderr

    def refused(self, message, *options):
        code, said = self.check(*options)
        self.assertEqual(code, 1, said)
        # Not within a word: "equal: " is the end of "unequal: ".
        self.assertRegex(said, r"(?<![A-Za-z])" + re.escape(message))
        self.assertNotIn("Traceback", said)

    def line(self, changed):
        file = self.place / "folding.txt"
        text = file.read_bytes()
        self.assertIn(f"\n{CLASS}  #".encode(), text)
        file.write_bytes(text.replace(f"\n{CLASS}  #".encode(), f"\n{changed}  #".encode()))

    def names(self, change):
        file = self.place / "version-names.json"
        data = json.loads(file.read_text("utf-8"))
        change(data["cases"])
        file.write_text(json.dumps(data, ensure_ascii=False), "utf-8")

    def header(self, key, change):
        file = self.place / "folding.txt"
        text = file.read_bytes().decode("utf-8")
        said = re.search(f"^# {key}: (\\w+)$", text, re.M)
        file.write_bytes((text[:said.start(1)] + change(said[1]) + text[said.end(1):]).encode())

    def another_class(self, added):
        """With the numbers and the sum of the header made to fit, so that the check behind them is reached."""
        file = self.place / "folding.txt"
        file.write_bytes(file.read_bytes() + f"{added}\n".encode())
        text = file.read_bytes().decode("utf-8")
        lines = [line.partition("#")[0].strip() for line in text.splitlines() if not line.startswith("#")]
        self.header("classes", lambda _: str(len(lines)))
        self.header("pairs", lambda _: str(sum(len(line.split()) - 1 for line in lines)))
        self.header("sha256", lambda _: hashlib.sha256("".join(f"{line}\n" for line in lines).encode()).hexdigest())

    def cases(self, change):
        file = self.place / "folding-cases.json"
        data = json.loads(file.read_text("utf-8"))
        change(data)
        file.write_text(json.dumps(data, ensure_ascii=False), "utf-8")

    def twice(self, name, key, before, added):
        """In the text itself: read as JSON the first of the two would be gone."""
        file = self.place / name
        text = file.read_text("utf-8")
        self.assertIn(before, text)
        file.write_text(text.replace(before, added, 1), "utf-8")
        self.refused(f"{name} has the key {key!r} twice")

    def test_kind_of_cases_twice(self):
        self.twice("folding-cases.json", "equal", "{", '{"equal": [["a", "b"]],')

    def test_key_of_a_version_name_case_twice(self):
        self.twice("version-names.json", "a", '"a":', '"a": "x", "a":')

    def test_unchanged(self):
        for options in ((), ("-O",)):
            code, said = self.check(*options)
            self.assertEqual(code, 0, said)

    def test_changed_code_point(self):
        self.line(CLASS.replace("FF01", "FF00"))
        self.refused("the SHA-256 is wrong")

    def test_changed_code_point_optimised(self):
        self.line(CLASS.replace("FF01", "FF00"))
        self.refused("the SHA-256 is wrong", "-O")

    def test_two_spaces(self):
        self.line(CLASS.replace(" ", "  ", 1))
        self.refused("is no data line")

    def test_tab(self):
        self.line(CLASS.replace(" ", "\t", 1))
        self.refused("is no data line")

    def test_prefix_of_hex(self):
        self.line(CLASS.replace("0021", "0x21"))
        self.refused("is no data line")

    def test_lower_case(self):
        self.line(CLASS.lower())
        self.refused("is no data line")

    def test_no_cases_of_version_names(self):
        self.names(lambda cases: cases.clear())
        self.refused("there are no version name cases")

    def test_case_without_one_of_its_texts(self):
        file = self.place / "version-names.json"
        whole = file.read_bytes()
        for key in ("id", "a", "b", "expect", "why"):
            for what, change in (("missing", lambda case: case.pop(key)),
                                 ("empty", lambda case: case.update({key: ""})),
                                 ("no text", lambda case: case.update({key: 1}))):
                with self.subTest(key, what=what):
                    file.write_bytes(whole)
                    self.names(lambda cases: change(cases[0]))
                    self.refused(f"{key} is missing or no text")

    def test_folding_case_twice(self):
        file = self.place / "folding-cases.json"
        whole = file.read_bytes()
        for kind in ("equal", "unequal"):
            for step in (1, -1):
                with self.subTest(kind, step=step):
                    file.write_bytes(whole)
                    a, b = json.loads(whole)[kind][0][::step]
                    self.cases(lambda cases: cases[kind].append([a, b]))
                    self.refused(f"{kind}: {a!r} {b!r} is there already")

    def test_class_of_one_unit(self):
        self.another_class("E000")
        self.refused("is no data line")

    def test_swapped_pair_with_another_answer(self):
        def again(cases):
            first = cases[0]
            other = "different" if first["expect"] != "different" else "same"
            cases.append({**first, "id": "again", "a": first["b"], "b": first["a"], "expect": other})

        self.names(again)
        self.refused("the two names are in another case already")

    def test_number_of_classes(self):
        self.header("classes", lambda said: str(int(said) + 1))
        self.refused("the number of classes is wrong")

    def test_number_of_pairs(self):
        self.header("pairs", lambda said: str(int(said) + 1))
        self.refused("the number of pairs is wrong")

    def test_header_twice(self):
        # In front of the right one, which would otherwise be the one that counts.
        file = self.place / "folding.txt"
        text = file.read_bytes()
        self.assertEqual(text.count(b"\n# classes: "), 1)
        file.write_bytes(text.replace(b"\n# classes: ", b"\n# classes: 1\n# classes: "))
        self.refused("folding.txt does not have each header once")

    def test_one_carriage_return(self):
        file = self.place / "folding.txt"
        text = file.read_bytes()
        start = text.index(f"\n{CLASS}  #".encode()) + 1
        end = text.index(b"\n", start)
        file.write_bytes(text[:end] + b"\r" + text[end:])
        self.refused("folding.txt has a carriage return")

    def test_unit_in_two_classes(self):
        self.another_class("E000 0021")
        self.refused("a unit is in two classes")

    def test_surrogate(self):
        self.another_class("E000 D800")
        self.refused("a class has a surrogate")

    def test_equal_case_that_does_not_hold(self):
        self.cases(lambda cases: cases["equal"].append(["a", "b"]))
        self.refused("equal: 'a' 'b'")

    def test_unequal_case_that_does_not_hold(self):
        self.cases(lambda cases: cases["unequal"].append(["a", "a"]))
        self.refused("unequal: 'a' 'a'")

    def test_case_with_two_times_the_same_text(self):
        self.cases(lambda cases: cases["equal"].append(["a", "a"]))
        self.refused("equal: both sides are 'a'")

    def test_message_in_another_code_page(self):
        with mock.patch.dict(os.environ, {"PYTHONIOENCODING": "cp950"}):
            self.cases(lambda cases: cases["equal"].append(["\u53d1", "a"]))
            self.refused("equal: '\u53d1' 'a'")

    def test_licence_file_named_twice(self):
        file = self.place / "folding.txt"
        text = file.read_bytes()
        self.assertEqual(text.count(b"(licenses/FastPdf-folding.txt)"), 1)
        for again in (b"(licenses/Unicode.txt)", b"(./licenses/Unicode.txt)"):
            with self.subTest(again):
                file.write_bytes(text.replace(b"(licenses/FastPdf-folding.txt)", again))
                self.refused("folding.txt does not name two licence files")

    def test_header_of_another_form(self):
        file = self.place / "folding.txt"
        whole = file.read_bytes().decode("utf-8")
        for name, pattern, put in (("version", r"^# version: .*\n", ""),
                                   ("version", r"(?<=^# version: )\d+", "0"),
                                   ("made", r"^# made: .*\n", ""),
                                   ("made", r"(?<=^# made: )\S+", "24.12.2026"),
                                   ("source, width and symbols", r"(?<=, commit )[0-9a-f]{40}", "8166678"),
                                   ("source, width and symbols", r"(?<=that file )[0-9a-f]{64}", "a941"),
                                   ("source, Han", r"^# source, Han:.*\n", ""),
                                   ("source, case", r"^(# source, case:.*\n)", r"\1\1"),
                                   ("licence", r"^# licence:", "# license:")):
            with self.subTest(name, put=put):
                changed, count = re.subn(pattern, put, whole, flags=re.M)
                self.assertEqual(count, 1)
                file.write_bytes(changed.encode())
                self.refused(f"the header {name!r} is not there once or is not well formed")

    def test_date_that_is_none(self):
        file = self.place / "folding.txt"
        changed, count = re.subn(rb"(?m)(?<=^# made: )\S+", b"2026-13-01", file.read_bytes())
        self.assertEqual(count, 1)
        file.write_bytes(changed)
        self.refused("2026-13-01 is no date")

    def test_licence_file_that_is_not_there(self):
        file = self.place / "folding.txt"
        text = file.read_bytes()
        self.assertEqual(text.count(b"(licenses/Unicode.txt)"), 1)
        file.write_bytes(text.replace(b"(licenses/Unicode.txt)", b"(../licenses/Unicode.txt)"))
        self.refused("there is no licence file ../licenses/Unicode.txt")
        file.write_bytes(text.replace(b"(licenses/Unicode.txt)", b""))
        self.refused("folding.txt does not name two licence files")

    def test_no_equal_cases(self):
        self.cases(lambda cases: cases["equal"].clear())
        self.refused("there are no equal cases")

    def test_no_unequal_cases(self):
        self.cases(lambda cases: cases["unequal"].clear())
        self.refused("there are no unequal cases")

    def rewritten(self, name, content, message):
        (self.place / name).write_text(json.dumps(content), "utf-8")
        self.refused(message)

    def test_folding_cases_of_another_shape(self):
        good = [["a", "A"]]
        for content, message in (([], "folding-cases.json is not an object"),
                                 ({"unequal": good}, "there are no equal cases"),
                                 ({"equal": good}, "there are no unequal cases"),
                                 ({"equal": 1, "unequal": good}, "there are no equal cases"),
                                 ({"equal": [1], "unequal": good}, "equal: 1 is not two texts"),
                                 ({"equal": ["ab"], "unequal": good}, "equal: 'ab' is not two texts"),
                                 ({"equal": [["a"]], "unequal": good}, "equal: ['a'] is not two texts"),
                                 ({"equal": [["a", 1]], "unequal": good}, "equal: ['a', 1] is not two texts")):
            with self.subTest(message, content=content):
                self.rewritten("folding-cases.json", content, message)

    def test_version_names_of_another_shape(self):
        for content, message in (([], "there are no version name cases"),
                                 ({}, "there are no version name cases"),
                                 ({"cases": 1}, "there are no version name cases"),
                                 ({"cases": [1]}, "the version name case 1 is not an object")):
            with self.subTest(message, content=content):
                self.rewritten("version-names.json", content, message)

    def top(self, name, change, message):
        file = self.place / name
        whole = file.read_text("utf-8")
        data = json.loads(whole)
        change(data)
        file.write_text(json.dumps(data, ensure_ascii=False), "utf-8")
        try:
            self.refused(message)
        finally:
            # The next of several cases begins with the whole file, also when this one failed.
            file.write_text(whole, "utf-8")

    def test_version_that_is_no_positive_whole_number(self):
        for name in ("folding-cases.json", "version-names.json"):
            message = f"{name}: version is not a positive whole number"
            with self.subTest(name, version="missing"):
                self.top(name, lambda data: data.pop("version"), message)
            for version in (0, -1, 1.0, "1", True, None):
                with self.subTest(name, version=version):
                    self.top(name, lambda data: data.update(version=version), message)

    def test_unknown_key_at_the_top(self):
        for name, key in (("folding-cases.json", "equals"), ("folding-cases.json", "rules"),
                          ("version-names.json", "case")):
            with self.subTest(name, key=key):
                self.top(name, lambda data: data.update({key: []}), f"{name} has unknown keys: ['{key}']")

    def test_expect_of_another_shape(self):
        message = "version-names.json: expect does not give a text for same, possible and different"
        for what, change in (("missing", lambda data: data.pop("expect")),
                             ("no object", lambda data: data.update(expect=["same", "possible", "different"])),
                             ("one less", lambda data: data["expect"].pop("possible")),
                             ("one more", lambda data: data["expect"].update(perhaps="x")),
                             ("no text", lambda data: data["expect"].update(same=1)),
                             ("empty", lambda data: data["expect"].update(same="")),
                             ("blank", lambda data: data["expect"].update(same=" "))):
            with self.subTest(what):
                self.top("version-names.json", change, message)

    def test_id_used_twice(self):
        self.names(lambda cases: cases.append({**cases[0], "a": "x.sql", "b": "y.sql"}))
        self.refused("the id is used twice")

    def test_unknown_expect(self):
        self.names(lambda cases: cases[0].update(expect="perhaps"))
        self.refused("unknown expect")

    def test_a_and_b_the_same(self):
        self.names(lambda cases: cases[0].update(b=cases[0]["a"]))
        self.refused("a and b are the same")


if __name__ == "__main__":
    unittest.main()
