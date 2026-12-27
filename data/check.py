"""Checks that folding.txt is whole, that the cases beside it hold and that version-names.json is whole.

It does not judge names by the rules; each tool that has them does that with these cases. See README.md in this folder.
"""
import hashlib
import json
import pathlib
import re

HERE = pathlib.Path(__file__).parent


def need(holds, message):
    """Unlike assert, this stays with -O and PYTHONOPTIMIZE."""
    if not holds:
        raise SystemExit(message)


text = (HERE / "folding.txt").read_bytes().decode("utf-8")
need("\r" not in text, "folding.txt has a carriage return")
headers = re.findall(r"^# (classes|pairs|sha256): (\w+)$", text, re.M)
need(sorted(key for key, _ in headers) == ["classes", "pairs", "sha256"], "folding.txt does not have each header once")
said = dict(headers)
lines = []
for number, line in enumerate(text.removesuffix("\n").split("\n"), 1):
    if not line.startswith("#"):
        need(re.fullmatch(r"[0-9A-F]{4}( [0-9A-F]{4})+(  #.*)?", line), f"folding.txt line {number} is no data line")
        lines.append(line.partition("#")[0].strip())
classes = [[int(point, 16) for point in line.split()] for line in lines]
points = [point for one in classes for point in one]
need(said.get("classes") == str(len(classes)), "the number of classes is wrong")
need(said.get("pairs") == str(len(points) - len(classes)), "the number of pairs is wrong")
need(said.get("sha256") == hashlib.sha256("".join(f"{line}\n" for line in lines).encode()).hexdigest(), "the SHA-256 is wrong")
need(len(set(points)) == len(points), "a unit is in two classes")
need(not any(0xD800 <= point < 0xE000 for point in points), "a class has a surrogate")

folded = {point: one[0] for one in classes for point in one}
cases = json.loads((HERE / "folding-cases.json").read_text("utf-8"))
for kind in ("equal", "unequal"):
    need(cases[kind], f"there are no {kind} cases")
    for a, b in cases[kind]:
        # Outside the Basic Multilingual Plane nothing is folded, so whole characters do here as well.
        same = [folded.get(ord(c), ord(c)) for c in a] == [folded.get(ord(c), ord(c)) for c in b]
        need(same == (kind == "equal"), f"{kind}: {a!r} {b!r}")

ids, pairs = set(), set()
names = json.loads((HERE / "version-names.json").read_text("utf-8"))["cases"]
need(names, "there are no version name cases")
for case in names:
    for key in ("id", "a", "b", "expect", "why"):
        need(isinstance(case.get(key), str) and case[key], f"case {case.get('id')}: {key} is missing or no text")
    name, pair = case["id"], frozenset((case["a"], case["b"]))
    need(case["expect"] in ("same", "possible", "different"), f"case {name}: unknown expect")
    need(case["a"] != case["b"], f"case {name}: a and b are the same")
    need(name not in ids, f"case {name}: the id is used twice")
    need(pair not in pairs, f"case {name}: the two names are in another case already")
    ids.add(name)
    pairs.add(pair)
print("fine")
