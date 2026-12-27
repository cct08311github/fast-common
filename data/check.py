"""Checks that folding.txt is whole and that the cases beside it hold. See README.md in this folder."""
import hashlib
import json
import pathlib
import re

HERE = pathlib.Path(__file__).parent

text = (HERE / "folding.txt").read_bytes().decode("utf-8")
said = dict(re.findall(r"^# (classes|pairs|sha256): (\w+)$", text, re.M))
lines = [line.partition("#")[0].strip() for line in text.split("\n")]
lines = [line for line in lines if line]
classes = [[int(point, 16) for point in line.split()] for line in lines]
points = [point for one in classes for point in one]
assert int(said["classes"]) == len(classes)
assert int(said["pairs"]) == len(points) - len(classes)
assert said["sha256"] == hashlib.sha256("".join(f"{line}\n" for line in lines).encode()).hexdigest()
assert all(len(one) > 1 for one in classes)
assert len(set(points)) == len(points), "a unit is in two classes"
assert all(point < 0x10000 and not 0xD800 <= point < 0xE000 for point in points)

folded = {point: one[0] for one in classes for point in one}
cases = json.loads((HERE / "folding-cases.json").read_text("utf-8"))
for kind in ("equal", "unequal"):
    assert cases[kind]
    for a, b in cases[kind]:
        # Outside the Basic Multilingual Plane nothing is folded, so whole characters do here as well.
        same = [folded.get(ord(c), ord(c)) for c in a] == [folded.get(ord(c), ord(c)) for c in b]
        assert same == (kind == "equal"), f"{kind}: {a!r} {b!r}"

names = json.loads((HERE / "version-names.json").read_text("utf-8"))["cases"]
assert len({case["id"] for case in names}) == len(names)
assert all(case["expect"] in ("same", "possible", "different") for case in names)
print("fine")
