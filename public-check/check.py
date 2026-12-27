#!/usr/bin/env python3
"""Stops private things before they reach GitHub. See README.md in this folder.

Looks at everything Git would send: commit authors and messages, tags, file
names and the whole content of every new file. Never prints what it found,
only the rule and the place, because its own output may be public too.
"""

import argparse
import bisect
import fnmatch
import io
import json
import os
import re
import subprocess
import sys
import zipfile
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

EMAIL = re.compile(r"[A-Za-z0-9][A-Za-z0-9._%+-]*@([A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,})\b")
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
OFFICE = re.compile(r"\.(?:docx|docm|dotx|xlsx|xlsm|xltx|pptx|pptm|potx)$", re.I)
OFFICE_PERSON = re.compile(
    r"<(?:dc:creator|cp:lastModifiedBy|Company|Manager)>\s*([^<\s][^<]*)<|<(?:\w+:)?(?:author|author [^>]*)>\s*([^<\s][^<]*)<"
    r"|\bw:author=\"([^\"]+)\"", re.I
)
PDF_PERSON = re.compile(rb"/Author\s*\(((?:\\.|[^\\)])+)\)")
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
        """Every object of `(id, path)` pairs with its type and content."""
        if not names:
            return
        asked = "".join(f"{name}\n" for name, _ in names).encode()
        # One answer at a time would deadlock on full pipes, so Git writes to a file object of ours.
        out = subprocess.run(["git", "-C", self.folder, "cat-file", "--batch"], input=asked, capture_output=True, check=True)
        stream = io.BytesIO(out.stdout)
        for name, path in names:
            header = stream.readline().split()
            if len(header) != 3:
                raise SystemExit(f"public-check: object {name} is missing; fetch the whole history first")
            content = stream.read(int(header[2]))
            stream.read(1)
            yield name, path, header[1].decode(), content


class Allowed:
    """What a person already looked at. `reviewed <commit>` or `<rule> <file pattern> <regular expression>`."""

    def __init__(self, folder):
        self.reviewed, self.lines = [], []
        file = Path(folder, ALLOW_FILE)
        if not file.exists():
            return
        for number, line in enumerate(file.read_text("utf-8").splitlines(), 1):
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
    before = r"(?<![A-Za-z0-9])" if term[0].isascii() and term[0].isalnum() else ""
    after = r"(?![A-Za-z0-9])" if term[-1].isascii() and term[-1].isalnum() else ""
    return re.compile(before + pattern + after, re.I)


class Check:
    def __init__(self, git):
        self.git = git
        self.allowed = Allowed(git.folder)
        self.terms = [term_pattern(term) for term in read_terms(git.folder)]
        self.found, self.unseen = [], []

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
        for number, pattern in enumerate(self.terms, 1):
            if pattern.search(path):
                self.report(f"private-term {number}", f"a file name in {place}")
        if FORBIDDEN_NAME.search(path) and not self.allowed("file-name", path, path):
            self.report("file-name", path)

    def author(self, name, path, place):
        name = name.strip()
        if name and not TOOL_AUTHOR.match(name) and not self.allowed("author", path, name):
            self.report("author", place)

    def file(self, content, path, place):
        if OFFICE.search(path):
            return self.office(content, path, place)
        if content.startswith(b"%PDF"):
            for match in PDF_PERSON.finditer(content):
                raw = match[1]
                name = raw.decode("utf-16", "replace") if raw[:2] in (b"\xfe\xff", b"\xff\xfe") else raw.decode("latin-1")
                self.author(name, path, place)
        binary = b"\0" in content[:8000] or content.startswith(b"%PDF")
        if binary and content[:2] not in (b"\xff\xfe", b"\xfe\xff"):
            self.unseen.append(path)
        for text in decoded(content):
            self.text(text, path, place, binary)

    def office(self, content, path, place):
        try:
            with zipfile.ZipFile(io.BytesIO(content)) as package:
                for part in package.infolist():
                    if part.file_size > LARGEST_PART:
                        self.report("unreadable", place)
                        continue
                    if not part.filename.lower().endswith((".xml", ".rels", ".vml")):
                        continue
                    text = package.read(part).decode("utf-8", "replace")
                    for match in OFFICE_PERSON.finditer(text):
                        self.author(next(filter(None, match.groups())), path, place)
                    # Word splits a sentence over many elements.
                    self.text(re.sub(r"<[^>]*>", "", text), path, f"{place}!{part.filename}")
        except (zipfile.BadZipFile, NotImplementedError, RuntimeError, EOFError):
            self.report("unreadable", place)

    def header(self, content, kind, name):
        """A commit or an annotated tag."""
        text = content.decode("utf-8", "replace")
        head, _, message = text.partition("\n\n")
        place = f"{kind} {name[:12]}"
        for line in head.split("\n"):
            person = re.match(r"(?:author|committer|tagger) (.*) <([^>]*)> \d+ [+-]\d{4}$", line)
            if person:
                if not COMMIT_EMAIL.fullmatch(person[2]):
                    self.report("commit-email", place)
                for number, pattern in enumerate(self.terms, 1):
                    if pattern.search(person[1]):
                        self.report(f"private-term {number}", place)
        self.text(message, "", place)

    def pushed(self, news, known):
        """All objects reachable from `news` that `known` does not have."""
        known = [name for name in [*known, *self.allowed.reviewed] if self.git.has(name)]
        listed = self.git.text("rev-list", "--objects", *news, "--not", *known)
        names = [(line.split(" ", 1) + [""])[:2] for line in listed.split("\n") if line]
        for name, path, kind, content in self.git.objects(names):
            if kind in ("commit", "tag"):
                self.header(content, kind, name)
            elif kind == "blob":
                self.file(content, path, path)
        # An unchanged file under a new name is no new object, so names are read from the commits.
        commits = self.git.text("rev-list", *news, "--not", *known).split()
        for commit in commits:
            listed = self.git.run("diff-tree", "--root", "--no-commit-id", "-r", "-m", "-z", "--name-only", "--diff-filter=d", commit)
            for path in {part.decode("utf-8", "replace") for part in listed.split(b"\0") if part}:
                self.name(path, f"commit {commit[:12]}")
        return len(commits)

    def tree(self, commit):
        listed = self.git.run("ls-tree", "-r", "-z", commit).split(b"\0")
        names = []
        for line in filter(None, listed):
            about, path = line.split(b"\t", 1)
            _, kind, name = about.decode().split()
            if kind == "blob":
                names.append((name, path.decode("utf-8", "replace")))
                self.name(names[-1][1], "the tree")
        for _, path, _, content in self.git.objects(names):
            self.file(content, path, path)
        return len(names)


def decoded(content):
    """The text of a file in the encodings the tools' own tests use. Binary files are searched as they are."""
    if content[:2] in (b"\xff\xfe", b"\xfe\xff"):
        return [content.decode("utf-16", "replace")]
    texts = [content.decode("utf-8", "replace")]
    if b"\0" in content[:8000]:
        # Text inside programs and images: Windows stores it as UTF-16 at either offset.
        texts += [content.decode("utf-16-le", "replace"), content[1:].decode("utf-16-le", "replace")]
    elif texts[0].encode() != content:
        # Not UTF-8. A UTF-8 file may hold the replacement character itself, so that is no sign of it.
        texts += [content.decode(name, "replace") for name in ("cp950", "gb18030")]
    return texts


def pre_push(check, lines):
    """Git's own list on standard input: local name, local id, remote name, remote id."""
    news = [parts[1] for parts in map(str.split, lines) if len(parts) == 4 and parts[1] != NO_COMMIT]
    names = [parts[2] for parts in map(str.split, lines) if len(parts) == 4]
    for name in names:
        check.text(name, "", "a branch name")
    remote = check.git.text("for-each-ref", "--format=%(objectname)", "refs/remotes").split()
    return check.pushed(news, remote) if news else 0


def github(check, event_name, event):
    """One push or pull request, from the file GitHub Actions leaves in GITHUB_EVENT_PATH."""
    if event_name == "pull_request":
        request = event["pull_request"]
        # A description may be edited after the push; its history on GitHub keeps the old text.
        check.text(f"{request['title']}\n{request['body'] or ''}", "", "the pull request's title or description")
        check.text(request["head"]["ref"], "", "a branch name")
        return check.pushed([request["head"]["sha"]], [request["base"]["sha"]])
    if event_name != "push":
        raise SystemExit(f"public-check: does not know the event {event_name}")
    if event["after"] == NO_COMMIT:
        return 0
    check.text(event["ref"], "", "a branch name")
    known = [event["before"]] if check.git.has(event["before"]) else []
    main = f"origin/{event['repository']['default_branch']}"
    if event["ref"] != f"refs/heads/{event['repository']['default_branch']}" and check.git.has(main):
        known.append(main)
    return check.pushed([event["after"]], known)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--repository", default=".")
    ways = parser.add_subparsers(dest="way", required=True)
    ways.add_parser("pre-push", help="as a Git hook")
    ways.add_parser("github", help="inside GitHub Actions")
    ways.add_parser("tree", help="every file of one commit").add_argument("commit", nargs="?", default="HEAD")
    ways.add_parser("history", help="every branch and tag, without the reviewed marks")
    asked = parser.parse_args()

    git = Git(asked.repository)
    git.folder = git.text("rev-parse", "--show-toplevel")
    check = Check(git)
    if asked.way == "pre-push":
        looked = f"{pre_push(check, sys.stdin.read().splitlines())} new commits"
    elif asked.way == "github":
        event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text("utf-8"))
        looked = f"{github(check, os.environ['GITHUB_EVENT_NAME'], event)} new commits"
    elif asked.way == "tree":
        looked = f"{check.tree(asked.commit)} files"
    else:
        check.allowed.reviewed = []
        looked = f"{check.pushed(['--all'], [])} commits"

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
