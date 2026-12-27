#!/usr/bin/env python3
"""Stops private things before they reach GitHub. See README.md in this folder.

Looks at everything Git would send: commit authors and messages, tags, file
names and the whole content of every new file. Never prints what it found,
only the rule and the place, because its own output may be public too.
"""

import argparse
import bisect
import codecs
import fnmatch
import html
import io
import json
import lzma
import os
import re
import subprocess
import sys
import zipfile
import zlib
from pathlib import Path

ALLOW_FILE = ".public-check-allow"
NO_COMMIT = "0" * 40
LARGEST_PART = 64 * 1024 * 1024

# A commit may name only addresses that GitHub hides or that belong to a tool.
COMMIT_EMAIL = re.compile(
    r"(?:[^@\s]+@users\.noreply\.github\.com|noreply@(?:github|anthropic|openai)\.com)", re.I
)
# RFC 2606 and RFC 6761 names, which can never be a real address.
RESERVED_HOST = re.compile(r"(?:^|\.)(?:example(?:\.(?:com|net|org)(?:\.\w\w)?)?|test|invalid|localhost)$", re.I)

# The look behind keeps one long word from being tried again from each of its letters.
EMAIL = re.compile(r"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]+@([A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,})\b")
NOT_A_PERSON = re.compile(r"(?:^git@github\.com|@openssh\.com|@libssh\.org)$", re.I)

# How keys begin. Written in parts, so that other checks do not take this file for one that holds a key.
KEY_FORMS = "|".join(
    (
        r"-----BEGIN (?:[A-Z]+ )*PRIVATE" r" KEY(?: BLOCK)?-----",
        r"PuTTY-User" r"-Key-File-\d",
        r"\b(?:gh[pousr]" r"_[A-Za-z0-9]{36}|github" r"_pat_[A-Za-z0-9_]{60,})",
        r"\bglpat" r"-[A-Za-z0-9_-]{20}",
        r"\b(?:AKIA|ASIA)" r"[A-Z0-9]{16}\b",
        r"\bAIza" r"[A-Za-z0-9_-]{35}",
        r"\bsk" r"-(?:ant|proj|svcacct)-[A-Za-z0-9_-]{20,}",
        r"\bxox" r"[abeoprs]-[A-Za-z0-9-]{10,}",
        r"\bnpm" r"_[A-Za-z0-9]{36}\b",
        r"\bpypi" r"-[A-Za-z0-9_-]{50,}",
        r"Account" r"Key=[A-Za-z0-9+/=]{40,}",
    )
)

RULES = {
    "secret": re.compile(KEY_FORMS),
    "private-address": re.compile(
        r"(?<![\d.])(?:10\.\d{1,3}|192\.168|172\.(?:1[6-9]|2\d|3[01]))\.\d{1,3}\.\d{1,3}(?![\d.])"
    ),
    "private-host": re.compile(
        r"(?<![\w.-])(?!(?:[\w-]+\.)*example\.)[a-z0-9][a-z0-9-]*(?:\.[a-z0-9-]+)*\.(?:corp|lan|intranet|internal)\b(?![\w(.-])", re.I
    ),
    "home-folder": re.compile(
        r"(?<![\w.])/(?:Users|home)/(?!(?:runner|user|x|u|me|name|someone|Shared)\b)[A-Za-z0-9][\w.-]*"
        r"|(?<![\w.])(?:/mnt)?/[a-z]/Users/(?!(?:Public|Private|Default|runneradmin|user|x|me|name|someone)\b)[A-Za-z0-9][\w.-]*"
        r"|/Volumes/[A-Za-z0-9]"
        r"|\b[A-Za-z]:(?:\\{1,2}|/)Users(?:\\{1,2}|/)(?!(?:Public|Private|Default|runneradmin|user|x|me|name|someone)\b)[^\\/\s\"'`<>|*?{}$%]+",
        re.I,
    ),
    "project-link": re.compile(r"claude\.ai/(?:code/)?(?:project|chat|share)/"),
}

FORBIDDEN_NAME = re.compile(
    r"(?:^|/)(?:\.env(?:\.(?!example$|sample$)[^/]*)?|id_(?:rsa|dsa|ecdsa|ed25519)|private-terms\.txt|[^/]+\.(?:pfx|p12|ppk|kdbx?|rdp|rdg|pst|ost|msg|eml|dmp))$",
    re.I,
)
OFFICE = re.compile(r"\.(?:do[ct][xm]|xl[st][xm]|xlsb|pp[st][xm]|pot[xm]|od[tsp])$", re.I)
OFFICE_PERSON = re.compile(
    r"<(?:dc:creator|meta:initial-creator|cp:lastModifiedBy|Company|Manager)>\s*([^<\s][^<]*)<"
    r"|<(?:\w+:)?author(?:\s[^<>]*)?>\s*([^<\s][^<]*)<"
    r"|\b(?:author|userName)=[\"']([^\"'<>]+)[\"']"
    # The people of comments, in Excel and PowerPoint.
    r"|<(?:\w+:)?(?:person|cmAuthor|author)\s(?:[^<>]*\s)?(?:displayName|name)=[\"']([^\"'<>]+)[\"']", re.I
)
ATTRIBUTE = re.compile(r"\s(?!xmlns)[\w:.-]+=(?:\"([^\"<>]*)\"|'([^'<>]*)')")
PDF_PERSON = re.compile(
    rb"/Author\s*(?:\(((?:\\.|[^\\)])+)\)|<([0-9A-Fa-f\s]+)>)"
    rb"|<dc:creator>\s*(?:<rdf:\w+[^<>]*>\s*)*([^<\s][^<]*)<", re.S
)
TOOL_AUTHOR = re.compile(r"^\(?(?:anonymous|python-docx|openpyxl|unknown)\)?$", re.I)


class Git:
    def __init__(self, folder):
        self.folder = folder

    def run(self, *arguments, check=True):
        done = subprocess.run(["git", "-C", self.folder, *arguments], capture_output=True)
        if check and done.returncode:
            raise SystemExit(f"public-check: git {arguments[0]} failed: {done.stderr.decode(errors='replace').strip()}")
        return done.stdout if not done.returncode else None

    def text(self, *arguments, check=True):
        out = self.run(*arguments, check=check)
        return None if out is None else out.decode("utf-8", "replace").strip()

    def has(self, name):
        return self.run("cat-file", "-e", f"{name}^{{commit}}", check=False) is not None

    def objects(self, names):
        """The type and content of each object, only one in memory at a time."""
        pipe = subprocess.PIPE
        with subprocess.Popen(["git", "-C", self.folder, "cat-file", "--batch"], stdin=pipe, stdout=pipe) as batch:
            for name in names:
                # Git answers each question before it reads the next, so neither pipe can fill up.
                batch.stdin.write(f"{name}\n".encode())
                batch.stdin.flush()
                header = batch.stdout.readline().split()
                if len(header) != 3:
                    raise SystemExit(f"public-check: object {name} is missing; fetch the whole history first")
                content = batch.stdout.read(int(header[2]))
                batch.stdout.read(1)
                yield name, header[1].decode(), content

    def changed(self, commit):
        """The id and the whole path of every file that a commit brings, against each of its parents."""
        raw = self.run("diff-tree", "--root", "--no-commit-id", "-r", "-m", "-z", "--diff-filter=d", commit).split(b"\0")
        return {(about.split()[3].decode(), path.decode("utf-8", "replace")) for about, path in zip(raw[::2], raw[1::2])}


class Allowed:
    """What a person already looked at. `reviewed <commit>` or `<rule> <file pattern> <regular expression>`."""

    def __init__(self, text=""):
        self.reviewed, self.lines = [], []
        for number, line in enumerate(text.splitlines(), 1):
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            parts = line.split(None, 2)
            if parts[0] == "reviewed" and len(parts) == 2 and re.fullmatch(r"[0-9a-f]{40}", parts[1]):
                self.reviewed.append(parts[1])
            elif len(parts) == 3 and (parts[0] in RULES or parts[0] in ("email", "author", "file-name")):
                self.lines.append((parts[0], parts[1], re.compile(parts[2])))
            else:
                raise SystemExit(f"public-check: {ALLOW_FILE} line {number} is not understood")

    def __call__(self, rule, path, found):
        return any(
            rule == r and fnmatch.fnmatchcase(path, pattern) and wanted.fullmatch(found)
            for r, pattern, wanted in self.lines
        )


def read_terms(folder):
    """Words only the owner knows: names, the company, its programs. They must not be in any repository."""
    text = os.environ.get("FAST_PRIVATE_TERMS")
    if not text:
        named = os.environ.get("FAST_PRIVATE_TERMS_FILE")
        file = Path(named) if named else Path(folder).resolve().parent / "private-terms.txt"
        if named and not file.is_file():
            raise SystemExit("public-check: FAST_PRIVATE_TERMS_FILE names no file")
        text = file.read_text("utf-8-sig") if file.is_file() else ""
    terms = [line.strip() for line in text.splitlines()]
    return [term for term in terms if term and not term.startswith("#")]


def term_pattern(term):
    pattern = r"\s*".join(re.escape(part) for part in term.split())
    # A short Latin name must not match inside another word; Chinese has no word boundaries.
    before, after = r"(?<![A-Za-z0-9])", r"(?![A-Za-z0-9])"
    if len(term) > 3:
        # Names in programs join words: someAcmeClient, ACMEClient. Three letters would be found in any long key.
        before = rf"(?:{before}|(?-i:(?<=[a-z0-9])(?=[A-Z])))"
        after = rf"(?:{after}|(?-i:(?<=[a-z])(?=[A-Z0-9])|(?<=[A-Z])(?=[A-Z][a-z])))"
    before = before if term[0].isascii() and term[0].isalnum() else ""
    after = after if term[-1].isascii() and term[-1].isalnum() else ""
    return re.compile(before + pattern + after, re.I)


class Check:
    def __init__(self, git):
        self.git = git
        self.allowed = Allowed()
        self.terms = [term_pattern(term) for term in read_terms(git.folder)]
        self.found, self.unseen = [], []

    def allow(self, commit):
        """Goes by the exceptions that the commit itself holds, not by what lies in the folder just now."""
        self.allowed = Allowed(self.git.text("cat-file", "blob", f"{commit}:{ALLOW_FILE}", check=False) or "")

    def report(self, rule, place):
        if (rule, place) not in self.found:
            self.found.append((rule, place))

    def text(self, text, path, place, binary=False):
        starts = None

        def line_of(at):
            nonlocal starts
            if starts is None:
                starts = [match.end() for match in re.finditer("\n", text)]
            return bisect.bisect_right(starts, at) + 1

        for rule, pattern in RULES.items():
            for match in pattern.finditer(text):
                if not self.allowed(rule, path, match[0]):
                    self.report(rule, f"{place}:{line_of(match.start())}")
        # Compressed bytes look like short words and addresses now and then.
        for match in () if binary else EMAIL.finditer(text):
            fine = RESERVED_HOST.search(match[1]) or NOT_A_PERSON.search(match[0]) or COMMIT_EMAIL.fullmatch(match[0])
            if not fine and not self.allowed("email", path, match[0]):
                self.report("email", f"{place}:{line_of(match.start())}")
        for number, pattern in enumerate(self.terms, 1):
            for match in pattern.finditer(text):
                if not binary or len(match[0].encode()) > 4:
                    self.report(f"private-term {number}", f"{place}:{line_of(match.start())}")

    def name(self, path, place):
        # The name itself may be the secret, so a hit names the object, not the file.
        self.text(path, path, f"a file name in {place}")
        if FORBIDDEN_NAME.search(path) and not self.allowed("file-name", path, path):
            self.report("file-name", path)

    def author(self, name, path, place):
        name = name.strip()
        if name and not TOOL_AUTHOR.match(name) and not self.allowed("author", path, name):
            self.report("author", place)

    def file(self, content, path):
        if OFFICE.search(path):
            return self.office(content, path)
        texts, binary = decoded(content)
        if content.startswith(b"%PDF"):
            binary = True
            for match in PDF_PERSON.finditer(content):
                raw = match[1] or match[3] or bytes.fromhex((digits := "".join(match[2].decode().split())) + "0" * (len(digits) % 2))
                self.author(raw.decode("utf-16" if raw[:2] in (b"\xfe\xff", b"\xff\xfe") else "latin-1", "replace"), path, path)
        if binary:
            self.unseen.append(path)
        for text in texts:
            self.text(text, path, path, binary)

    def office(self, content, path):
        try:
            with zipfile.ZipFile(io.BytesIO(content)) as package:
                for part in package.infolist():
                    if part.is_dir():
                        continue
                    if part.file_size > LARGEST_PART:
                        self.report("unreadable", path)
                        continue
                    if not part.filename.lower().endswith((".xml", ".rels", ".vml")):
                        # Pictures, and whole files inside this one.
                        self.file(package.read(part), f"{path}!{part.filename}")
                        continue
                    text = decoded(package.read(part))[0][0]
                    for match in OFFICE_PERSON.finditer(text):
                        self.author(html.unescape(next(filter(None, match.groups()))), path, path)
                    # Word splits a sentence over many elements.
                    self.text(html.unescape(re.sub(r"<[^<>]*>", "", text)), path, f"{path}!{part.filename}")
                    # Links, names of pictures and the like.
                    values = "\n".join(double or single for double, single in ATTRIBUTE.findall(text))
                    self.text(html.unescape(values), path, f"{path}!{part.filename} attribute")
        except (zipfile.BadZipFile, zlib.error, lzma.LZMAError, NotImplementedError, RuntimeError, EOFError, OSError, ValueError):
            self.report("unreadable", path)

    def header(self, content, kind, name):
        """A commit or an annotated tag."""
        head, _, message = content.partition(b"\n\n")
        place = f"{kind} {name[:12]}"
        # A line that begins with a space continues the one before it.
        for line in re.split(rb"\n(?! )", head):
            what, _, value = line.partition(b" ")
            if what in (b"author", b"committer", b"tagger"):
                person = re.fullmatch(rb"(.*?) ?<([^<>]*)> -?\d+ [+-]\d+", value)
                if not person or not COMMIT_EMAIL.fullmatch(person[2].decode("utf-8", "replace")):
                    self.report("commit-email", place)
                for text in decoded(value)[0]:
                    for number, pattern in enumerate(self.terms, 1):
                        if pattern.search(text):
                            self.report(f"private-term {number}", place)
            elif what == b"mergetag":
                self.header(value.replace(b"\n ", b"\n"), "tag in commit", name)
        for text in decoded(message)[0]:
            self.text(text, "", place)

    def pushed(self, new, known):
        """All objects reachable from `new` that `known` does not have."""
        known = [name for name in [*known, *self.allowed.reviewed] if self.git.has(name)]
        listed = self.git.text("rev-list", "--objects", new, "--not", *known)
        # Git cuts a path here at a line end and gives only one of several, so the commits say the rest.
        paths = {name: {path} for name, _, path in (line.partition(" ") for line in listed.split("\n") if line)}
        commits = self.git.text("rev-list", new, "--not", *known).split()
        for commit in commits:
            for name, path in self.git.changed(commit):
                # An unchanged file under a new name is no new object.
                self.name(path, f"commit {commit[:12]}")
                if name in paths:
                    paths[name].add(path)
        for name, kind, content in self.git.objects(paths):
            if kind in ("commit", "tag"):
                self.header(content, kind, name)
            elif kind == "blob":
                for path in sorted(paths[name]):
                    self.file(content, path)
        return len(commits)

    def history(self):
        for name in self.git.text("for-each-ref", "--format=%(refname:short)").splitlines():
            self.text(name, "", "a branch or tag name")
        return self.pushed("--all", [])

    def tree(self, commit):
        listed = self.git.run("ls-tree", "-r", "-z", commit).split(b"\0")
        paths = {}
        for line in filter(None, listed):
            about, path = line.split(b"\t", 1)
            _, kind, name = about.decode().split()
            if kind == "blob":
                paths.setdefault(name, []).append(path.decode("utf-8", "replace"))
                self.name(paths[name][-1], "the tree")
        for name, _, content in self.git.objects(paths):
            for path in paths[name]:
                self.file(content, path)
        return sum(map(len, paths.values()))


UTF16_UTF32 = ("utf-32-le", "utf-32-be", "utf-16-le", "utf-16-be")
MARKS = (
    # The mark of UTF-32 begins with that of UTF-16.
    (codecs.BOM_UTF32_LE, "utf-32"),
    (codecs.BOM_UTF32_BE, "utf-32"),
    (codecs.BOM_UTF16_LE, "utf-16"),
    (codecs.BOM_UTF16_BE, "utf-16"),
)
CONTROL = re.compile("[\0-\x08\x0e-\x1f]")


def strictly(content, encoding):
    try:
        return content.decode(encoding)
    except UnicodeDecodeError:
        return None


def decoded(content):
    """What the bytes say in every encoding they may be in, and whether they are no text at all."""
    for mark, encoding in MARKS:
        if content.startswith(mark):
            return [content.decode(encoding, "replace")], False
    text = strictly(content, "utf-8")
    if b"\0" not in content:
        if text is not None:
            return [text], False
        return [content.decode(name, "replace") for name in ("utf-8", "cp950", "gb18030", "utf-16-le", "utf-16-be")], False
    # Text without a mark. Wrong byte order gives text as well, of other characters, so all that fit are searched.
    texts = [text for text in (strictly(content, name) for name in UTF16_UTF32) if text and not CONTROL.search(text)]
    if texts:
        return texts if text is None else [text, *texts], False
    # Inside programs and pictures, Windows stores text as UTF-16 at either offset.
    pieces = [content[at:].decode(name, "replace") for name in ("utf-16-le", "utf-16-be") for at in (0, 1)]
    return [content.decode("utf-8", "replace"), *pieces], text is None


def pre_push(check, remote, lines):
    """Git's own list on standard input: local name, local id, remote name, remote id."""
    git, looked = check.git, 0
    # Only what this remote has is public there. Another one may be private.
    known = git.text("for-each-ref", "--format=%(objectname)", f"refs/remotes/{remote}/").split()
    for _, new, name, old in map(str.split, lines):
        if new == NO_COMMIT:
            continue
        check.allow(new)
        check.text(name, "", "a branch name")
        looked += check.pushed(new, [*known, old])
    return looked


def github(check, event_name, event):
    """One push or pull request, from the file GitHub Actions leaves in GITHUB_EVENT_PATH."""
    if event_name == "pull_request":
        request = event["pull_request"]
        check.allow(request["head"]["sha"])
        # A description may be edited after the push; its history on GitHub keeps the old text.
        check.text(f"{request['title']}\n{request['body'] or ''}", "", "the pull request's title or description")
        check.text(request["head"]["ref"], "", "a branch name")
        return check.pushed(request["head"]["sha"], [request["base"]["sha"]])
    if event_name != "push":
        raise SystemExit(f"public-check: does not know the event {event_name}")
    if event["after"] == NO_COMMIT:
        return 0
    check.allow(event["after"])
    check.text(event["ref"], "", "a branch name")
    known = [event["before"]] if check.git.has(event["before"]) else []
    main = f"origin/{event['repository']['default_branch']}"
    if event["ref"] != f"refs/heads/{event['repository']['default_branch']}" and check.git.has(main):
        known.append(main)
    return check.pushed(event["after"], known)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--repository", default=".")
    ways = parser.add_subparsers(dest="way", required=True)
    ways.add_parser("pre-push", help="as a Git hook").add_argument("remote", help="its name, or its address if it has none")
    ways.add_parser("github", help="inside GitHub Actions")
    ways.add_parser("tree", help="every file of one commit").add_argument("commit", nargs="?", default="HEAD")
    ways.add_parser("history", help="every branch and tag, without the reviewed marks")
    asked = parser.parse_args()

    git = Git(asked.repository)
    git.folder = git.text("rev-parse", "--show-toplevel")
    check = Check(git)
    if asked.way == "pre-push":
        looked = f"{pre_push(check, asked.remote, sys.stdin.read().splitlines())} new commits"
    elif asked.way == "github":
        event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text("utf-8"))
        looked = f"{github(check, os.environ['GITHUB_EVENT_NAME'], event)} new commits"
    elif asked.way == "tree":
        check.allow(asked.commit)
        looked = f"{check.tree(asked.commit)} files"
    else:
        check.allow("HEAD")
        check.allowed.reviewed = []
        looked = f"{check.history()} commits"

    for path in sorted(set(check.unseen)):
        print(f"public-check: look at it yourself, pictures and packed files cannot be read: {path}", file=sys.stderr)
    for rule, place in check.found:
        print(f"public-check: {rule}: {place}", file=sys.stderr)
    if check.found:
        print(
            f"public-check: {len(check.found)} findings, nothing should be pushed. A later commit does not remove them: "
            "change the commit that brought them in.",
            file=sys.stderr,
        )
        return 1
    terms = f"{len(check.terms)} private terms" if check.terms else "WITHOUT the list of private terms"
    print(f"public-check: {looked}, nothing found, {terms}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
