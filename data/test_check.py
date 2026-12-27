"""Each test copies this folder, changes one thing and really runs the check."""

import json
import shutil
import subprocess
import sys
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORK = HERE.parent / "artifacts" / "data-check"
# The first class with more than two units.
CLASS = "0021 FE15 FE57 FF01"


class Check(unittest.TestCase):
    def setUp(self):
        self.place = WORK / self.id().rsplit(".", 1)[-1]
        shutil.rmtree(self.place, ignore_errors=True)
        shutil.copytree(HERE, self.place, ignore=shutil.ignore_patterns("__pycache__"))

    def check(self, *options):
        return subprocess.run([sys.executable, *options, "check.py"], cwd=self.place, capture_output=True).returncode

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

    def test_unchanged(self):
        self.assertEqual(self.check(), 0)
        self.assertEqual(self.check("-O"), 0)

    def test_changed_code_point(self):
        self.line(CLASS.replace("FF01", "FF00"))
        self.assertNotEqual(self.check(), 0)

    def test_changed_code_point_optimised(self):
        self.line(CLASS.replace("FF01", "FF00"))
        self.assertNotEqual(self.check("-O"), 0)

    def test_two_spaces(self):
        self.line(CLASS.replace(" ", "  ", 1))
        self.assertNotEqual(self.check(), 0)

    def test_tab(self):
        self.line(CLASS.replace(" ", "\t", 1))
        self.assertNotEqual(self.check(), 0)

    def test_prefix_of_hex(self):
        self.line(CLASS.replace("0021", "0x21"))
        self.assertNotEqual(self.check(), 0)

    def test_lower_case(self):
        self.line(CLASS.lower())
        self.assertNotEqual(self.check(), 0)

    def test_no_cases_of_version_names(self):
        self.names(lambda cases: cases.clear())
        self.assertNotEqual(self.check(), 0)

    def test_case_without_b(self):
        self.names(lambda cases: cases[0].pop("b"))
        self.assertNotEqual(self.check(), 0)

    def test_swapped_pair_with_another_answer(self):
        def again(cases):
            first = cases[0]
            other = "different" if first["expect"] != "different" else "same"
            cases.append({**first, "id": "again", "a": first["b"], "b": first["a"], "expect": other})

        self.names(again)
        self.assertNotEqual(self.check(), 0)


if __name__ == "__main__":
    unittest.main()
