"""Checks that folding.txt is whole, that the cases beside it hold, each of them there once,
and that version-names.json is whole.

Of both JSON files it also checks that no key stands twice, that version is a positive whole number and that the top
level has no unknown key; of version-names.json, that expect gives a text for same, possible and different. 說明 and
rules there are for people and are not looked at.

It does not judge names by the rules; each tool that has them does that with these cases. See README.md in this folder.
"""
import datetime
import hashlib
import json
import pathlib
import re

HERE = pathlib.Path(__file__).parent


def need(holds, message):
    """Unlike assert, this stays with -O and PYTHONOPTIMIZE."""
    if not holds:
        raise SystemExit(message)


def load(name):
    """Of a key that stands twice only the last would count, and what stood before it would not be checked."""
    def once(pairs):
        found = {}
        for key, value in pairs:
            need(key not in found, f"{name} has the key {key!r} twice")
            found[key] = value
        return found

    return json.loads((HERE / name).read_text("utf-8"), object_pairs_hook=once)


def top_level(name, data, keys):
    version = data.get("version")
    need(type(version) is int and version > 0, f"{name}: version is not a positive whole number")
    unknown = sorted(set(data) - {"version", *keys})
    need(not unknown, f"{name} has unknown keys: {ascii(unknown)}")


text = (HERE / "folding.txt").read_bytes().decode("utf-8")
need("\r" not in text, "folding.txt has a carriage return")
for line in (r"version: [1-9][0-9]*", r"made: \d{4}-\d{2}-\d{2} on \S.*",
             r"source, width and symbols: .+ commit [0-9a-f]{40},\n#   SHA-256 of that file [0-9a-f]{64}",
             r"source, Han: \S.*", r"source, case: \S.*"):
    name = line.partition(":")[0]
    need(len(re.findall(f"^# {name}:", text, re.M)) == 1 and re.search(f"^# {line}$", text, re.M),
         f"folding.txt: the header {name!r} is not there once or is not well formed")
made = re.search(r"^# made: (\S+)", text, re.M)[1]
try:
    datetime.date.fromisoformat(made)
except ValueError:
    raise SystemExit(f"folding.txt: {made} is no date")
licence = re.findall(r"^# licence: .*(?:\n#   .*)*", text, re.M)
need(len(licence) == 1, "folding.txt: the header 'licence' is not there once or is not well formed")
files = re.findall(r"\(([^()\n]+\.txt)\)", licence[0])
need(len(files) == 2 and len({(HERE / file).resolve() for file in files}) == 2,
     "folding.txt does not name two licence files")
for file in files:
    # From the folder of folding.txt.
    need((HERE / file).is_file(), f"folding.txt: there is no licence file {file}")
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
cases = load("folding-cases.json")
need(isinstance(cases, dict), "folding-cases.json is not an object")
tried = set()
for kind in ("equal", "unequal"):
    need(isinstance(cases.get(kind), list) and cases[kind], f"there are no {kind} cases")
    for pair in cases[kind]:
        need(isinstance(pair, list) and len(pair) == 2 and all(isinstance(one, str) for one in pair), f"{kind}: {pair!r} is not two texts")
        a, b = pair
        # Outside the Basic Multilingual Plane nothing is folded, so whole characters do here as well.
        same = [folded.get(ord(c), ord(c)) for c in a] == [folded.get(ord(c), ord(c)) for c in b]
        need(same == (kind == "equal"), f"{kind}: {a!r} {b!r}")
        need(a != b, f"{kind}: both sides are {a!r}, which tries nothing")
        # Swapped it tries the same.
        need(frozenset(pair) not in tried, f"{kind}: {a!r} {b!r} is there already")
        tried.add(frozenset(pair))
top_level("folding-cases.json", cases, ("equal", "unequal"))

ids, pairs = set(), set()
top = load("version-names.json")
names = top.get("cases") if isinstance(top, dict) else None
need(isinstance(names, list) and names, "there are no version name cases")
for case in names:
    need(isinstance(case, dict), f"the version name case {case!r} is not an object")
    for key in ("id", "a", "b", "expect", "why"):
        need(isinstance(case.get(key), str) and case[key], f"case {case.get('id')}: {key} is missing or no text")
    name, pair = case["id"], frozenset((case["a"], case["b"]))
    need(case["expect"] in ("same", "possible", "different"), f"case {name}: unknown expect")
    need(case["a"] != case["b"], f"case {name}: a and b are the same")
    need(name not in ids, f"case {name}: the id is used twice")
    need(pair not in pairs, f"case {name}: the two names are in another case already")
    ids.add(name)
    pairs.add(pair)
top_level("version-names.json", top, ("說明", "expect", "cases", "rules"))
expect = top.get("expect")
need(isinstance(expect, dict) and sorted(expect) == ["different", "possible", "same"]
     and all(isinstance(text, str) and text.strip() for text in expect.values()),
     "version-names.json: expect does not give a text for same, possible and different")
print("fine")
