#!/usr/bin/env python3
"""Stops private things before they reach GitHub. See README.md in this folder.

Looks at everything Git would send: commit authors and messages, tags, file
names and the whole content of every new file. Never prints what it found,
only the rule and the place, because its own output may be public too.
"""

import argparse
import array
import bisect
import codecs
import fnmatch
import html
import io
import json
import lzma
import os
import re
import string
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
EMAIL = re.compile(r"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]+@([A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,})")
NOT_A_PERSON = re.compile(r"(?:^git@github\.com|@openssh\.com|@libssh\.org)$", re.I)

# How keys begin. Written in parts, so that other checks do not take this file for one that holds a key.
# Python's \b and \w take Chinese for letters, so what stands next to a key or a name is given in ASCII.
KEY_FORMS = "|".join(
    (
        r"-----BEGIN (?:[A-Z]+ )*PRIVATE" r" KEY(?: BLOCK)?-----",
        r"PuTTY-User" r"-Key-File-\d",
        r"(?<![A-Za-z0-9])(?:gh[pousr]" r"_[A-Za-z0-9]{36}|github" r"_pat_[A-Za-z0-9_]{60,})",
        r"(?<![A-Za-z0-9])glpat" r"-[A-Za-z0-9_-]{20}",
        r"(?<![A-Za-z0-9])(?:AKIA|ASIA)" r"[A-Z0-9]{16}(?![A-Za-z0-9])",
        r"(?<![A-Za-z0-9])AIza" r"[A-Za-z0-9_-]{35}",
        r"(?<![A-Za-z0-9])sk" r"-(?:ant|proj|svcacct)-[A-Za-z0-9_-]{20,}",
        r"(?<![A-Za-z0-9])xox" r"[abeoprs]-[A-Za-z0-9-]{10,}",
        r"(?<![A-Za-z0-9])npm" r"_[A-Za-z0-9]{36}(?![A-Za-z0-9])",
        r"(?<![A-Za-z0-9])pypi" r"-[A-Za-z0-9_-]{50,}",
        r"Account" r"Key=[A-Za-z0-9+/=]{40,}",
    )
)

# A compiler's option of one letter, -isystem, -iquote or -idirafter, also inside brackets or a list with `;`.
# What follows it is not part of its name. A written line end or tab may stand right before it.
OPTION = "(?:" + "|".join(
    rf"(?<={name})(?:(?<![^\s\"'`=,;(\[{{]{name})|(?<=\\[ntr]{name}))"
    for name in ("-[A-Za-z]", "-isystem", "-iquote", "-idirafter")
) + ")"
# What may stand before a path from the root: no letter of a longer path or of a web address. Such an option and the
# name of this machine are not part of one.
# What follows begins with a slash or a backslash. Asked for first, so that the rest is tried at few places.
BEFORE_A_ROOT = rf"(?=[/\\])(?:(?<![A-Za-z0-9_.])|{OPTION}|(?<=file://localhost))"
# Slashes may be written with backslashes before them, as JSON does. The boundary then stands before those, so that
# a web address written that way is left alone.
ESCAPED_ROOT = BEFORE_A_ROOT + r"(?<!\\)"
ESCAPED = r"\\{1,8}/"
# Between the folders of a path with a drive letter.
BETWEEN = r"(?:\\{1,8}|\\{0,8}/)"

RULES = {
    "secret": re.compile(KEY_FORMS),
    "private-address": re.compile(
        r"(?<!\d)(?<!\d\.)(?:10\.\d{1,3}|192\.168|172\.(?:1[6-9]|2\d|3[01]))\.\d{1,3}\.\d{1,3}(?!\.?\d)"
    ),
    "private-host": re.compile(
        r"(?<![A-Za-z0-9_-])(?<![A-Za-z0-9_]\.)(?!(?:[A-Za-z0-9_-]+\.)*example\.)"
        r"[a-z0-9][a-z0-9-]*(?:\.[a-z0-9-]+)*\.(?:corp|lan|intranet|internal)(?![A-Za-z0-9_(-]|\.[A-Za-z0-9_])",
        re.I,
    ),
    # A user name may be in any language. The \b after the names that are fine stays Unicode, so a longer one is not,
    # and neither is one that goes on after a dot or a hyphen.
    "home-folder": re.compile(
        r"(?:" + BEFORE_A_ROOT + r"/(?:Users|home)/|" + ESCAPED_ROOT + ESCAPED + r"(?:Users|home)" + ESCAPED + r")"
        r"(?!(?:runner|user|x|u|me|name|someone|Shared)\b(?![.-]\w))[^\W_][\w.-]*"
        r"|(?:" + BEFORE_A_ROOT + r"(?:/mnt)?/[a-z]/Users/|" + ESCAPED_ROOT + r"(?:" + ESCAPED + r"mnt)?" + ESCAPED
        + r"[a-z]" + ESCAPED + r"Users" + ESCAPED + r")"
        r"(?!(?:Public|Private|Default|runneradmin|user|x|me|name|someone)\b(?![.-]\w))[^\W_][\w.-]*"
        # As macOS writes it, it may follow anything, as a linker's option does. Check.text leaves out web addresses.
        r"|(?-i:/Volumes/)[^\W_][\w.-]*"
        # In other letters, the boundary leaves the path of a web address alone.
        r"|(?<![A-Za-z0-9_.-])/Volumes/[^\W_][\w.-]*"
        # The letter of a written line end or tab may stand right before the drive.
        r"|(?=[A-Za-z]:)(?:(?<![A-Za-z0-9])|(?<=\\[ntr])|" + OPTION + r")[A-Za-z]:" + BETWEEN + r"Users" + BETWEEN
        + r"(?!(?:Public|Private|Default|runneradmin|user|x|me|name|someone)\b(?![.-]\w))[^\\/\s\"'`<>|*?{}$%]+",
        re.I,
    ),
    "project-link": re.compile(r"claude\.ai/(?:code/)?(?:project|chat|share)/", re.I),
}

# A web address ends at a space, a quote or an angle bracket, and here also at a backslash and at Chinese punctuation.
WEB_ADDRESS = re.compile(r"""https?://[^\s"'`<>\\\u3000-\u303f\uff00-\uffef]*""", re.I)
# Only behind one of these is a `/Volumes/` in a web address taken for its path, and not for one written after it.
OF_A_PATH = frozenset(string.ascii_letters + string.digits + "_.-")
FORBIDDEN_NAME = re.compile(
    r"(?:^|/)(?:\.env(?:\.(?!example$|sample$)[^/]*)?|id_(?:rsa|dsa|ecdsa|ed25519)|private-terms\.txt|[^/]+\.(?:pfx|p12|ppk|kdbx?|rdp|rdg|pst|ost|msg|eml|dmp))$",
    re.I,
)
OFFICE = re.compile(r"\.(?:do[ct][xm]|xl[st][xm]|xlsb|pp[st][xm]|pot[xm]|od[tspg]|ot[tsp]|vsd[xm])$", re.I)
# What follows the name of an element. A value in quotes may hold `>`. Each part begins with a quote and no part
# goes past `<`, so there is one way to read a tag and a broken one takes no longer.
ATTRIBUTES = r"""[^<>"']*(?:(?:"[^"<]*"|'[^'<]*')[^<>"']*)*"""
VALUE = r"""\s*=\s*(?:"([^"<]+)"|'([^'<]+)')"""
# The end of the start tag of an element that has content: `<a/>` has none, and what follows it is not its own.
OPENED = rf"(?:\s{ATTRIBUTES})?(?<!/)>\s*([^<\s][^<]*)<"
# The elements of OpenDocument that name a person in the text of a document.
ODF_PERSON = (
    "meta:(?:initial-creator|printed-by|creator-initials)"
    "|text:(?:author-name|author-initials|initial-creator|creator|printed-by"
    "|sender-(?:firstname|lastname|initials|email|company))"
)
OFFICE_PERSON = re.compile(
    rf"<(?:dc:creator|cp:lastModifiedBy|Company|Manager|{ODF_PERSON}){OPENED}|<(?:[\w.-]+:)?author{OPENED}", re.I
)
# A file of properties may give their namespaces any prefix, or none. Elsewhere such a name may be of the content.
# The Open XML SDK keeps the core properties in a .psmdcp file.
PROPERTY_PART = re.compile(r"(?:^|/)(?:docProps/[^/]+|meta\.xml|[^/]+\.psmdcp)$", re.I)
OFFICE_PROPERTY = re.compile(
    rf"<(?:[\w.-]+:)?(?:creator|initial-creator|lastModifiedBy|printed-by|Company|Manager){OPENED}", re.I
)
XML_PARTS = (".xml", ".rels", ".vml", ".psmdcp")
# One attribute of a tag. Only from where its name begins, so that a long word takes no longer.
NAMED_ATTRIBUTE = re.compile(r"""(?<![\w:.-])([\w:.-]+)\s*=\s*(?:"([^"<]*)"|'([^'<]*)')""")
AUTHOR_ATTRIBUTE = re.compile(r"(?:^|[:.-])(?:author|userName)$", re.I)
# The people of comments, in Excel, PowerPoint and Visio, those who share an Excel workbook and those with views in it.
PERSON_TAG = re.compile(r"<(?:[\w.-]+:)?(?:person|cmAuthor|author|userInfo|customWorkbookView|AuthorEntry)\s", re.I)
ATTRIBUTE = re.compile(r"""\s(?!xmlns)[\w:.-]+\s*=\s*(?:"([^"<]*)"|'([^'<]*)')""")
# Every repeat has a bound, so that no file takes long. The end is not asked for: a longer author is one as well.
PDF_PERSON = re.compile(
    rb"/Author\s{0,100}(?:(\()|<([0-9A-Fa-f\s]{1,4000}))"
    rb"|<dc:creator(?:\s[^<>]{0,500})?>\s*(?:<rdf:\w{1,20}(?:\s[^<>]{0,500})?>\s*){0,5}([^<\s][^<]{0,999})", re.S
)
# The names that XMP lists for a creator: every item, up to where the element ends.
PDF_XMP = re.compile(
    rb"<(/?)dc:creator(?:\s[^<>]{0,500}?)?(/?)>|<rdf:li(?:\s[^<>]{0,500})?(?<!/)>\s*([^<\s][^<]{0,999})", re.S
)
PDF_HEADER = re.compile(rb"%PDF-\d")
# How pictures and packed files begin. A small one may by chance read as text.
PICTURE_OR_PACKED = re.compile(
    rb"\x89PNG\r\n|\xff\xd8\xff|GIF8[79]a|BM.{4}\0\0\0\0|II\*\0|MM\0\*|RIFF.{4}WEBP|\0\0\x01\0"
    rb"|PK\x03\x04|PK\x05\x06|\x1f\x8b\x08|7z\xbc\xaf\x27\x1c|Rar!\x1a\x07|\xfd7zXZ\0|BZh[1-9]1AY&SY|\x28\xb5\x2f\xfd|MSCF\0\0\0\0",
    re.S,
)
# What may open or close a string of a PDF, or is escaped in it.
PDF_PARENTHESIS = re.compile(rb"\\.|[()]", re.S)
# A name in parentheses has both of them.
TOOL_AUTHOR = re.compile(r"^(\()?(?:anonymous|python-docx|openpyxl|unknown)(?(1)\))$", re.I)
# The second form is for comments and the like, where a quote may stand alone.
TAG = re.compile(rf"<(?![!?]){ATTRIBUTES}>|<[^<>]*>")
# Where a comment, a processing instruction or a CDATA section begins, and what ends each.
SECTION = re.compile(r"<!--|<\?|<!\[CDATA\[")
SECTION_ENDS = {"<!--": "-->", "<?": "?>", "<![CDATA[": "]]>"}
# The block that ends a signed tag. It begins at the last such line.
SIGNATURE = re.compile(
    rb"(?m)^-----BEGIN (PGP SIGNATURE|SSH SIGNATURE|SIGNED MESSAGE)-----$"
    rb"(?:(?!\n-----BEGIN )[\s\S])*?\n-----END \1-----\n*\Z"
)
# A line of a signature that holds nothing but its letters. In a header each line begins with a space.
SIGNATURE_LINE = re.compile(rb"(?m)^( ?)[A-Za-z0-9+/=]{40,}$")
# A character written as an escape in program code, data or markup.
ESCAPE = re.compile(
    r"\\u([dD][89abAB][0-9a-fA-F]{2})\\u([dD][c-fC-F][0-9a-fA-F]{2})"
    r"|(?:\\u\{([0-9a-fA-F]{1,6})\}|\\u([0-9a-fA-F]{4})|\\U([0-9a-fA-F]{8})|&#[xX]([0-9a-fA-F]{1,8});)"
    r"|&#([0-9]{1,8});"
)
# A line end, a tab or a return written as an escape, also one escaped again. Read from its first backslash only,
# so that a long row of them takes no longer.
SPACE_ESCAPE = re.compile(r"(?<!\\)\\+[ntr]")


# The control codes of a terminal, with the escape as it is or written out: the sequences that begin `ESC [`, with
# colours among them, the choice of a character set and `ESC ]` up to what ends it. No part may be the `\`, `%` or
# `&` that begins another way of writing a character.
def control_code(bare, written, inside=r"[^\x07\x1b\\\n]", before=r"(?<!\\)\\+", slashes=("", ""), titles=True, end=""):
    """The pattern, for an escape that stands as one of `bare` or as backslashes and one of `written`."""
    title = (
        rf"|\]{inside}{{0,2000}}(?:\x07|(?<!\\)\\+(?:a|x07|u0007|007{end})"
        # No backslash may follow what ends it, as that one could no longer begin a code.
        rf"|(?:(?:{bare})\\{slashes[0]}|(?<!\\)\\+{written}\\\\{slashes[1]})(?!\\))"
    )
    return rf"(?:{bare}|{before}{written})(?:\[[0-?]{{0,40}}[ -$'-/]{{0,4}}[@-\[\]-~]|[()][AB0]{title if titles else ''})"


USUAL_ESCAPE = (r"\x1b", r"(?:x1[bB]|u001[bB]|033|e)")
# As other tools write it: `cat -v`, pytest, printf and the shell among them.
OTHER_ESCAPE = (r"\x1b|\^\[|#x1[bB]", r"(?:x1[bB]|u001[bB]|0?33|[eE])")
OTHER_SIGN = re.compile(r"\^\[|#x1[bB]|\\(?:33|E)")
CODE = control_code(*USUAL_ESCAPE)
# A written code that takes only the last backslash before it. Those before may be the slashes of a path.
LAST_CODE = control_code(*USUAL_ESCAPE, before=r"\\")
# Text within `ESC ]` ends where the next one begins, so that openings without an end take no longer.
OTHER_INSIDE = r"(?:(?!\^\[\]|#x1[bB]\])[^\x07\x1b\\\n])"
OTHER_CODE = control_code(*OTHER_ESCAPE, OTHER_INSIDE)
OTHER_LAST_CODE = control_code(*OTHER_ESCAPE, OTHER_INSIDE, before=r"\\")
# Once more for the text within `ESC ]`, which may end in further ways: `ESC` written `\u{1b}`, the backslash of
# `ESC \\` twice or, behind an escape that is written out, once, and `^[\\` before what reads like another end.
TITLE_ESCAPE = (OTHER_ESCAPE[0], r"(?:x1[bB]|u001[bB]|u\{0{0,4}1[bB]\}|0?33|[eE])")
TITLE_SIGN = re.compile(rf"(?:{OTHER_ESCAPE[0]}|\\{TITLE_ESCAPE[1]})\]")
TITLE_INSIDE = r"(?:(?!\^\[[\]\\]|#x1[bB][\]\\])[^\x07\x1b\\\n])"
TITLE_SLASHES = (r"{1,2}", r"?")
TITLE_CODE = control_code(*TITLE_ESCAPE, TITLE_INSIDE, slashes=TITLE_SLASHES, end=r"|u\{0{0,5}7\}")
TITLE_LAST_CODE = control_code(*TITLE_ESCAPE, TITLE_INSIDE, before=r"\\", slashes=TITLE_SLASHES, end=r"|u\{0{0,5}7\}")
# One character of a web address written with percent signs, in as many bytes as UTF-8 takes for it.
TRAIL = "%[89ABab][0-9A-Fa-f]"
PERCENT = (
    rf"%[0-7][0-9A-Fa-f]|%[CDcd][0-9A-Fa-f]{TRAIL}|%[Ee][0-9A-Fa-f](?:{TRAIL}){{2}}|%[Ff][0-4](?:{TRAIL}){{3}}"
)
# Everything that may hide a thing or join what stands before it. The second one takes out written line ends and tabs
# as well, which also cuts a path written with backslashes, so both are searched.
SPACES = re.compile(rf"(?P<space>{SPACE_ESCAPE.pattern})")


class Codes:
    """What finds the control codes of one kind, alone and along with everything else that may hide a thing."""

    def __init__(self, code, last):
        self.alone = re.compile(rf"(?P<code>{code})")
        self.hidden = re.compile(rf"(?P<code>{code})|(?P<percent>{PERCENT})|{ESCAPE.pattern}")
        self.and_spaces = re.compile(rf"{SPACES.pattern}|{self.hidden.pattern}")
        self.but_backslashes = re.compile(rf"(?P<code>{last})|(?P<percent>{PERCENT})|{ESCAPE.pattern}")


USUAL = Codes(CODE, LAST_CODE)
# Read besides the usual ones, never instead: `^[` is common in expressions, where it begins no code.
OTHER = Codes(OTHER_CODE, OTHER_LAST_CODE)
TITLE = Codes(TITLE_CODE, TITLE_LAST_CODE)
# And with titles left as they are: what ends one may take the backslash of the code that follows.
NOT_TITLES = Codes(
    control_code(*TITLE_ESCAPE, titles=False), control_code(*TITLE_ESCAPE, before=r"\\", titles=False)
)
# Without the control codes, as what looks like one may be the beginning of a thing.
NO_CODES = (re.compile(rf"(?P<percent>{PERCENT})|{ESCAPE.pattern}"), ESCAPE)


class Git:
    def __init__(self, folder):
        self.folder = folder
        # A replacement is seen only here: what is pushed is the object as it was.
        self.environment = {**os.environ, "GIT_NO_REPLACE_OBJECTS": "1"}

    def run(self, *arguments, check=True, given=None):
        line = ["git", "-C", self.folder, *arguments]
        done = subprocess.run(line, input=given, capture_output=True, env=self.environment)
        if check and done.returncode:
            raise SystemExit(f"public-check: git {arguments[0]} failed: {done.stderr.decode(errors='replace').strip()}")
        return done.stdout if not done.returncode else None

    def text(self, *arguments, check=True, given=None):
        out = self.run(*arguments, check=check, given=given)
        # A name need not be UTF-8, and its bytes are wanted again. It may end in a space, so only the line end goes.
        return None if out is None else out.decode("utf-8", "surrogateescape").removesuffix("\n")

    def has(self, name):
        return self.run("cat-file", "-e", f"{name}^{{commit}}", check=False) is not None

    def commits_among(self, names):
        """Those that `has` would say yes to, asked in one go, as a remote may have very many."""
        asked = "".join(f"{name}^{{commit}}\n" for name in names).encode()
        answers = self.run("cat-file", "--batch-check", given=asked).splitlines()
        return [name for name, answer in zip(names, answers) if answer.split()[1:2] == [b"commit"]]

    def objects(self, names):
        """The type and content of each object, only one in memory at a time."""
        pipe = subprocess.PIPE
        with subprocess.Popen(["git", "-C", self.folder, "cat-file", "--batch"], stdin=pipe, stdout=pipe, env=self.environment) as batch:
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
        return {(about.split()[3].decode(), path.decode("utf-8", "surrogateescape")) for about, path in zip(raw[::2], raw[1::2])}


class Allowed:
    """What a person already looked at. `reviewed <commit>` or `<rule> <file pattern> <regular expression>`."""

    def __init__(self, text=""):
        self.reviewed, self.lines = [], []
        # Some editors begin a file with a mark.
        for number, line in enumerate(text.removeprefix("\ufeff").splitlines(), 1):
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            parts = line.split(None, 2)
            wrong = f"public-check: {ALLOW_FILE} line {number} is not understood"
            if parts[0] == "reviewed" and len(parts) == 2 and re.fullmatch(r"[0-9a-f]{40}", parts[1]):
                self.reviewed.append(parts[1])
            elif len(parts) == 3 and (parts[0] in RULES or parts[0] in ("email", "author", "file-name")):
                try:
                    self.lines.append((parts[0], parts[1], re.compile(parts[2])))
                except (re.error, OverflowError, RecursionError):
                    # Without the traceback, which would show the line.
                    raise SystemExit(wrong) from None
            else:
                raise SystemExit(wrong)

    def __call__(self, rule, path, found):
        return any(
            rule == r and fnmatch.fnmatchcase(path, pattern) and wanted.fullmatch(found)
            for r, pattern, wanted in self.lines
        )


def places_of_terms(git):
    """Where the list may lie: beside the work tree, beside the main one of a linked tree, beside the superproject."""
    yield Path(git.folder).resolve().parent
    common = git.text("rev-parse", "--path-format=absolute", "--git-common-dir", check=False)
    # A bare repository has no work tree beside which something could lie.
    if common and Path(common).name == ".git":
        yield Path(common).resolve().parent.parent
    above = git.text("rev-parse", "--show-superproject-working-tree", check=False)
    if above:
        yield Path(above).resolve().parent


def read_terms(git):
    """Words only the owner knows: names, the company, its programs. They must not be in any repository."""
    text = os.environ.get("FAST_PRIVATE_TERMS")
    if not text:
        named = os.environ.get("FAST_PRIVATE_TERMS_FILE")
        if named:
            file = Path(named)
            if not file.is_file():
                raise SystemExit("public-check: FAST_PRIVATE_TERMS_FILE names no file")
        else:
            beside = (place / "private-terms.txt" for place in places_of_terms(git))
            file = next((file for file in beside if file.is_file()), None)
        text = file.read_text("utf-8") if file else ""
    # Some editors and shells put a mark before the text, and it would be a part of the first term.
    terms = [line.strip() for line in text.lstrip("\ufeff").splitlines()]
    return [term for term in terms if term and not term.startswith("#")]


def spelled(term):
    """The pattern of a term's letters alone, whatever stands beside them."""
    return r"\s*".join(re.escape(part) for part in term.split())


def term_pattern(term):
    pattern = spelled(term)
    # A short Latin name must not match inside another word; Chinese has no word boundaries.
    before, after = r"(?<![A-Za-z0-9])", r"(?![A-Za-z0-9])"
    # Digits alone turn up by chance inside hashes, and a private term has no exception.
    if len(term) > 3 and not "".join(term.split()).isdigit():
        # Names in programs join words: someAcmeClient, ACMEClient. Three letters would be found in any long key.
        # A number beside a name is not part of it either: 2acme, ACME2, Acme1Client.
        before = rf"(?:{before}|(?-i:(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[0-9])(?=[a-z])|(?<=[A-Za-z])(?=[0-9])))"
        after = rf"(?:{after}|(?-i:(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[A-Za-z])(?=[0-9])|(?<=[0-9])(?=[A-Za-z])))"
    before = before if term[0].isascii() and term[0].isalnum() else ""
    after = after if term[-1].isascii() and term[-1].isalnum() else ""
    return re.compile(before + pattern + after, re.I)


class Check:
    def __init__(self, git):
        self.git = git
        self.allowed = Allowed()
        self.terms = [(re.compile(spelled(term), re.I), term_pattern(term)) for term in read_terms(git)]
        # The findings are the keys, in the order they were found.
        self.found, self.unseen = {}, []
        # Paths that hold something themselves, and so are never printed.
        self.hidden = set()

    def allow(self, commit):
        """Goes by the exceptions that the commit itself holds, not by what lies in the folder just now."""
        self.allowed = Allowed(self.git.text("cat-file", "blob", f"{commit}:{ALLOW_FILE}", check=False) or "")

    def report(self, rule, place):
        self.found[rule, place] = None

    def text(self, text, path, place, binary=False):
        """Whether anything was found."""
        hit = False

        def lines_of(text):
            starts = None

            def found(rule, at):
                nonlocal starts, hit
                if starts is None:
                    starts = [match.end() for match in re.finditer("\n", text)]
                hit = True
                self.report(rule, f"{place}:{bisect.bisect_right(starts, at) + 1}")

            return found

        # Where the exceptions held in the text as it stands, by rule and from left to right.
        held = {}

        def allowed(rule, match):
            fine = self.allowed(rule, path, match[0])
            if fine:
                held.setdefault(rule, []).append(match.span())
            return fine

        self.search(text, binary, lines_of(text), allowed)
        # A control code, a percent sign or an escape hides a word, or its letter joins what follows.
        if not binary and any(sign in text for sign in ("\\", "&#", "%", "\x1b", "^[", "#x1")):
            # Found once and only when asked for, as one address may hold very many paths.
            done, webs, percents, escapes = {text}, None, None, None
            for form, where in restored_forms(text):
                if form in done:
                    continue
                done.add(form)

                def allowed_restored(rule, match, where=where):
                    nonlocal webs, percents, escapes
                    if self.allowed(rule, path, match[0]):
                        return True
                    start, end = where(match.start())[0], where(match.end() - 1)[1]
                    # An exception may have been written for what stands at this very place.
                    spans = held.get(rule, [])
                    before = bisect.bisect_right(spans, (start, len(text))) - 1
                    if before >= 0 and end <= spans[before][1]:
                        return True
                    # In the path of a web address, slashes written with percent signs are its own, like any other.
                    if rule != "home-folder" or not match[0].lstrip("\\").startswith("/"):
                        return False
                    webs = web_paths(text) if webs is None else webs
                    before = bisect.bisect_right(webs, (start, len(text))) - 1
                    if before < 0 or start >= webs[before][1]:
                        return False
                    # Only percent signs belong to an address. A character written any other way is read as it is.
                    if percents is None:
                        percents = array.array("q", (sign.start() for sign in re.finditer("%", text)))
                        escapes = array.array("q", (escape.end() for escape in ESCAPE.finditer(text)))
                    at = webs[before][0]
                    sign, escape = bisect.bisect_left(percents, at), bisect.bisect_right(escapes, at)
                    return sign < len(percents) and percents[sign] < end and (escape == len(escapes) or escapes[escape] > end)

                self.search(form, binary, lines_of(form), allowed_restored)
        return hit

    def search(self, text, binary, found, allowed):
        webs = None
        for rule, pattern in RULES.items():
            for match in pattern.finditer(text):
                if match[0].startswith("/Volumes/") and text[match.start() - 1 : match.start()] in OF_A_PATH:
                    webs = [web.span() for web in WEB_ADDRESS.finditer(text)] if webs is None else webs
                    before = bisect.bisect_right(webs, (match.start(),)) - 1
                    if before >= 0 and match.start() < webs[before][1]:
                        continue
                if not allowed(rule, match):
                    found(rule, match.start())
        # Compressed bytes look like short words and addresses now and then.
        if not binary:
            self.addresses(text, found, allowed)
        self.words(text, binary, found)

    def addresses(self, text, found, allowed):
        for match in EMAIL.finditer(text):
            fine = RESERVED_HOST.search(match[1]) or NOT_A_PERSON.search(match[0]) or COMMIT_EMAIL.fullmatch(match[0])
            if not fine and not allowed("email", match):
                found("email", match.start())

    def words(self, text, binary, found):
        for number, (letters, pattern) in enumerate(self.terms, 1):
            # What stands beside a term is slow to try at every place, so the letters are looked for first.
            first = letters.search(text)
            for match in pattern.finditer(text, first.start()) if first else ():
                if not binary or len(match[0].encode()) > 4:
                    found(f"private-term {number}", match.start())

    def of_name(self, name, path, place):
        """A name as Git or a ZIP file holds it, read in every encoding it may be in. Whether anything was found."""
        texts = decoded(name.encode("utf-8", "surrogateescape"))[0]
        return any([self.text(text, path, place) for text in texts])

    def shown(self, path, blob):
        """What to print for a file."""
        return f"the file of object {blob[:12]}" if path in self.hidden else path

    def name(self, path, blob, place):
        # The name itself may be the secret, so a hit names the object, not the file.
        if self.of_name(path, path, f"a file name in {place}"):
            self.hidden.add(path)
        if FORBIDDEN_NAME.search(path) and not self.allowed("file-name", path, path):
            self.report("file-name", self.shown(path, blob))

    def author(self, name, path, place):
        name = name.strip()
        if name and not TOOL_AUTHOR.match(name) and not self.allowed("author", path, name):
            self.report("author", place)

    def file(self, content, path, shown):
        """Exceptions and the kind of file go by `path`; only `shown` is printed."""
        if OFFICE.search(path):
            return self.office(content, path, shown)
        texts, binary = decoded(content)
        # Readers accept some bytes before the mark of a PDF.
        # What only begins with %PDF is read as a PDF too, and as the text it may be.
        pdf = PDF_HEADER.search(content, 0, 1024) or content.startswith(b"%PDF")
        marked = content.startswith(tuple(mark for mark, _ in MARKS))
        if pdf:
            for match in PDF_PERSON.finditer(content):
                if match[1]:
                    raw = pdf_string(content, match.end(1))
                    # A tool may write its name in parentheses, which are then escaped.
                    if TOOL_AUTHOR.match(pdf_name(raw).replace("\\(", "(").replace("\\)", ")").strip()):
                        continue
                else:
                    raw = match[3] or bytes.fromhex((digits := "".join(match[2].decode().split())) + "0" * (len(digits) % 2))
                self.author(pdf_name(raw), path, shown)
            listed = False
            for match in PDF_XMP.finditer(content):
                if match[3] is None:
                    listed = not match[1] and not match[2]
                elif listed:
                    self.author(pdf_name(match[3]), path, shown)
        if pdf or to_look_at(content, texts, binary):
            self.unseen.append(shown)
        # A text may only name the format, so only a file that begins as a PDF does is not searched for addresses.
        binary = binary or bool(PDF_HEADER.match(content))
        for number, text in enumerate(texts):
            # What a mark says is text, even when not all of it fits.
            self.text(text, path, shown, binary and not (marked and number == 0))

    def office(self, content, path, shown):
        try:
            with zipfile.ZipFile(io.BytesIO(content)) as package:
                for number, part in enumerate(package.infolist(), 1):
                    # A name that is not marked as UTF-8 is read as cp437, which keeps every byte.
                    raw = part.orig_filename
                    if not part.flag_bits & 0x800:
                        raw = raw.encode("cp437").decode("utf-8", "surrogateescape")
                    # Python may take another name from an extra field, so both are searched.
                    names = dict.fromkeys((part.filename, raw))
                    # A name that holds something is not printed again as a place.
                    hit = any([self.of_name(name, path, f"a name inside {shown}") for name in names])
                    inside = f"{path}!{part.filename}"
                    place = f"{shown}!part {number}" if hit else f"{shown}!{part.filename}"
                    if part.is_dir():
                        continue
                    for name in names:
                        if FORBIDDEN_NAME.search(name) and not self.allowed("file-name", path, name):
                            self.report("file-name", place)
                    # Office writes no other methods, and some of them cannot be unpacked a piece at a time.
                    if part.file_size > LARGEST_PART or part.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED):
                        self.report("unreadable", shown)
                        continue
                    content = unpacked(package, part)
                    properties = PROPERTY_PART.search(part.filename)
                    if part.filename.lower().endswith(XML_PARTS):
                        for text in decoded(content)[0]:
                            self.part(text, path, shown, place, properties)
                        continue
                    # Pictures, and whole files inside this one.
                    self.file(content, inside, place)
                    # XML under another ending is read as XML as well. Its exceptions go by its own path, so its own
                    # place is printed.
                    texts, binary = decoded(content)
                    for text in () if binary else texts:
                        if text.lstrip("\ufeff \t\r\n").startswith("<"):
                            self.part(text, inside, place, place, properties)
        except (zipfile.BadZipFile, zlib.error, lzma.LZMAError, NotImplementedError, RuntimeError, EOFError, OSError, ValueError):
            self.report("unreadable", shown)

    def part(self, text, path, shown, place, properties):
        """As it stands, and with what CDATA holds written the usual way."""
        for form in dict.fromkeys((text, without_cdata(text))):
            self.xml(form, path, shown, place, properties)

    def xml(self, text, path, shown, place, properties):
        # Taking the tags away takes comments and processing instructions with them, so those are read on their own
        # too. A name may also stand behind one, or inside one.
        bodies = dict.fromkeys((text, *asides(text)))
        for body in bodies:
            for pattern in (OFFICE_PERSON, OFFICE_PROPERTY) if properties else (OFFICE_PERSON,):
                for match in pattern.finditer(body):
                    self.author(html.unescape(next(filter(None, match.groups()))), path, shown)
        for name in attribute_authors(text):
            self.author(html.unescape(name), path, shown)
        # Word splits a sentence over many elements, and cells of a table must not run into one word.
        # A space, not a line end, so that both give a finding the same line.
        for body in bodies:
            for between in ("", " "):
                self.text(html.unescape(TAG.sub(between, body)), path, place)
        # Links, names of pictures and the like.
        values = "\n".join(double or single for double, single in ATTRIBUTE.findall(text))
        self.text(html.unescape(values), path, f"{place} attribute")
        self.text(html.unescape(markup(text)), path, place)

    def header(self, content, kind, name):
        """A commit or an annotated tag."""
        head, _, message = content.partition(b"\n\n")
        # Chance letters of a signature now and then spell a private term, which has no exception.
        # Emptied, so lines keep their numbers. A tag ends with its signature, a commit holds it in a header.
        if kind != "commit" and (blocks := list(SIGNATURE.finditer(message))):
            at = blocks[-1].start()
            message = message[:at] + SIGNATURE_LINE.sub(rb"\1", message[at:])
        place = f"{kind} {name[:12]}"
        # A line that begins with a space continues the one before it.
        for line in re.split(rb"\n(?! )", head):
            what, _, value = line.partition(b" ")
            if what in (b"tree", b"parent", b"object", b"type"):
                continue
            if what == b"mergetag":
                self.header(value.replace(b"\n ", b"\n"), "tag in commit", name)
                continue
            if what in (b"author", b"committer", b"tagger"):
                person = re.fullmatch(rb"([^<>]*?) ?<([^<>]*)> -?\d+ [+-]\d+", value)
                if not person or not COMMIT_EMAIL.fullmatch(person[2].decode("utf-8", "replace")):
                    self.report("commit-email", place)
                # The name and the address.
                line = value
            elif what in (b"gpgsig", b"gpgsig-sha256"):
                line = SIGNATURE_LINE.sub(rb"\1", line)
            for text in decoded(line.replace(b"\n ", b"\n"))[0]:
                self.text(text, "", place)
        for text in decoded(message)[0]:
            self.text(text, "", place)

    def pushed(self, new, known):
        """All objects reachable from `new` that `known` does not have."""
        known = self.git.commits_among(list(dict.fromkeys([*known, *self.allowed.reviewed])))
        # On standard input, as a remote may have more branches than a command line holds.
        excluded = "".join(f"^{name}\n" for name in known).encode()
        listed = self.git.text("rev-list", "--objects", "--stdin", new, given=excluded)
        # Git cuts a path here at a line end and gives only one of several, so the commits say the rest.
        paths = {name: {path} for name, _, path in (line.partition(" ") for line in listed.split("\n") if line)}
        commits = self.git.text("rev-list", "--stdin", new, given=excluded).split()
        brought = set()
        for commit in commits:
            for name, path in self.git.changed(commit):
                brought.add(path)
                # An unchanged file under a new name is no new object.
                self.name(path, name, f"commit {commit[:12]}")
                if name in paths:
                    paths[name].add(path)
        for name, kind, content in self.git.objects(paths):
            if kind in ("commit", "tag"):
                self.header(content, kind, name)
            elif kind == "blob":
                # A name that was cut at a line end is not one of its own, and could show a part of the whole.
                cut = {path.split("\n")[0] for path in paths[name] if "\n" in path} - brought
                for path in sorted(paths[name] - cut):
                    # A tag may point to a tree or a file that no commit here brings.
                    if path and path not in brought:
                        self.name(path, name, f"object {name[:12]}")
                    self.file(content, path, self.shown(path, name))
        return len(commits)

    def history(self):
        for name in self.git.text("for-each-ref", "--format=%(refname:short)").split("\n"):
            self.of_name(name, "", "a branch or tag name")
        return self.pushed("--all", [])

    def tree(self, commit):
        listed = self.git.run("ls-tree", "-r", "-z", commit).split(b"\0")
        paths = {}
        for line in filter(None, listed):
            about, path = line.split(b"\t", 1)
            _, kind, name = about.decode().split()
            if kind == "blob":
                paths.setdefault(name, []).append(path.decode("utf-8", "surrogateescape"))
                self.name(paths[name][-1], name, "the tree")
        for name, _, content in self.git.objects(paths):
            for path in paths[name]:
                self.file(content, path, self.shown(path, name))
        return sum(map(len, paths.values()))


CHINESE = ("cp950", "gb18030")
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


def sections(text):
    """Comments, instructions and CDATA sections from left to right: the one that opens first holds what follows
    up to its own end. An opening without an end is passed over. Yields where it begins and ends, and its content."""
    at, endless = 0, set()
    while opened := SECTION.search(text, at):
        closing = SECTION_ENDS[opened[0]]
        # An end that was not found once is not looked for again, so that such openings take no longer.
        end = -1 if closing in endless else text.find(closing, opened.end())
        if end < 0:
            endless.add(closing)
            at = opened.end()
            continue
        at = end + len(closing)
        yield opened.start(), opened[0], text[opened.end() : end], at


def without_cdata(text):
    pieces, at = [], 0
    for start, opening, content, end in sections(text):
        if opening == "<![CDATA[":
            pieces += [text[at:start], html.escape(content)]
            at = end
    return "".join([*pieces, text[at:]])


def asides(text):
    """The text without its comments and processing instructions, and what those say, each on its line."""
    outside, inside, at = [], [], 0
    for start, opening, content, end in sections(text):
        if opening != "<![CDATA[":
            before = text[at:start]
            outside.append(before)
            # A space keeps two of them apart, and the line ends between them keep their count.
            # A section written in a comment is read like any other.
            inside += [" ", "\n" * before.count("\n"), without_cdata(content)]
            at = end
    return "".join([*outside, text[at:]]), "".join(inside)


def pdf_string(content, at):
    """A string of a PDF from behind its `(` up to the `)` that closes it, parentheses in pairs included.
    Only so far, so that no file takes long."""
    depth, end = 0, at + 1000
    for match in PDF_PARENTHESIS.finditer(content, at, end):
        if match[0] == b"(":
            depth += 1
        elif match[0] == b")":
            if not depth:
                return content[at : match.start()]
            depth -= 1
    return content[at:end]


def unpacked(package, part):
    """A piece at a time: read in one go, a part whose size is understated is unpacked whole before that shows."""
    with package.open(part) as stream:
        return b"".join(iter(lambda: stream.read(1024 * 1024), b""))


def attribute_authors(text):
    """The authors that the tags name. The same letters in the text of a document name nobody."""
    for tag in TAG.finditer(without_cdata(text)):
        if tag[0].startswith(("<!", "<?")):
            continue
        person = PERSON_TAG.match(tag[0])
        for name, double, single in NAMED_ATTRIBUTE.findall(tag[0]):
            if AUTHOR_ATTRIBUTE.search(name) or person and name.lower() in ("displayname", "name"):
                yield double or single


def without_value(attribute):
    value = 1 if attribute[1] is not None else 2
    before = attribute[0][: attribute.start(value) - attribute.start()]
    return before + "\n" * attribute[value].count("\n") + attribute[0][-1]


def markup(text):
    """What only the tags say: names of elements and attributes and the addresses of namespaces. The text and
    the other values are searched on their own, as are comments and instructions. Each tag stays on its line."""
    pieces, at = [], 0
    for tag in TAG.finditer(text):
        if not tag[0].startswith(("<!--", "<?")):
            pieces += ["\n" * text.count("\n", at, tag.start()), ATTRIBUTE.sub(without_value, tag[0])]
            at = tag.end()
    return "".join(pieces)


def restored(escape):
    """The character that a match of ESCAPE stands for, or the escape as it was when it is none."""
    high, low, braced, short, long, hexadecimal, number = escape.groups()
    if high:
        code = 0x10000 + ((int(high, 16) - 0xD800) << 10) + int(low, 16) - 0xDC00
    else:
        code = int(number) if number else int(braced or short or long or hexadecimal, 16)
    if code > 0x10FFFF or 0xD800 <= code <= 0xDFFF:
        return escape[0]
    # A line end written as an escape ends no line.
    return " " if code == 10 else chr(code)


def unhidden(text, hidden, code=" "):
    """The text with what `hidden` finds written as the one character it stands for, a control code as `code`, and
    a function that says where a character of that was in the text. No line ends come or go."""
    pieces, at, length = [], 0, 0
    # Where each replacement begins and ends, in the new text and in the old one. Arrays, as there may be very many.
    begins, ends, froms, tos = (array.array("q") for _ in range(4))
    for match in hidden.finditer(text):
        kind = match.lastgroup
        if kind == "code":
            plain = code
        elif kind == "space":
            plain = " "
        elif kind == "percent":
            try:
                plain = bytes.fromhex(match[0].replace("%", "")).decode("utf-8")
            except UnicodeDecodeError:
                continue
            plain = " " if plain in "\r\n" else plain
        else:
            plain = restored(ESCAPE.match(match[0]))
        if plain == match[0]:
            continue
        pieces += [text[at : match.start()], plain]
        length += match.start() - at
        begins.append(length)
        length += len(plain)
        ends.append(length)
        froms.append(match.start())
        at = match.end()
        tos.append(at)

    def where(index):
        before = bisect.bisect_right(begins, index) - 1
        if before < 0:
            return index, index + 1
        if index < ends[before]:
            return froms[before], tos[before]
        start = tos[before] + index - ends[before]
        return start, start + 1

    pieces.append(text[at:])
    return "".join(pieces), where


def kinds_of(text):
    """The kinds of control codes to read a text with."""
    signs = ((OTHER_SIGN, OTHER), (TITLE_SIGN, TITLE), (TITLE_SIGN, NOT_TITLES))
    return [USUAL, *(codes for sign, codes in signs if sign.search(text))]


def restored_forms(text):
    """Every way in which the text is read besides as it stands, each with its `where`, one at a time."""
    ways, spacing, coded = [], [], False
    for codes in kinds_of(text):
        ways += [(codes.hidden, " "), (codes.and_spaces, " ")]
        spacing.append(codes.and_spaces)
        if codes.alone.search(text):
            coded = True
            # A colour code may also stand in the middle of a word, as where a search marks what it found.
            ways += [(codes.hidden, ""), (codes.and_spaces, "")]
            if "\\" in text:
                ways.append((codes.but_backslashes, ""))
    if coded or "%" in text:
        ways += [(hidden, " ") for hidden in NO_CODES]
    for hidden, code in ways:
        form, where = unhidden(text, hidden, code)
        yield form, where
        # A backslash may itself have been written another way, so the line ends are taken out once more.
        if hidden not in spacing and "\\" in form:
            yield composed(form, where, SPACES)
    # An escape may itself have been written with percent signs or as a character of markup or program code. Its
    # control code is seen only after that. A real escape elsewhere in the text says nothing about these.
    form, where = unhidden(text, NO_CODES[0])
    if form.count("\x1b") > text.count("\x1b"):
        for codes in kinds_of(form):
            for code in (" ", ""):
                again, within = composed(form, where, codes.alone, code)
                yield again, within
                if "\\" in again:
                    yield composed(again, within, SPACES)


def composed(form, where, hidden, code=" "):
    """What `unhidden` makes of an already restored text, and where its characters were at first."""
    again, within = unhidden(form, hidden, code)

    def first(index):
        start, end = within(index)
        return where(start)[0], where(end - 1)[1]

    return again, first


def web_paths(text):
    """Where the web addresses of a text run, up to what they ask for or to the control code that follows them."""
    # An escape written with a backslash, or as markup writes it, has ended the address or the path by itself.
    ends = r"[?#\x1b]|\^\[|%07|%1[bB]"
    return [(web.start(), web.start() + len(re.split(ends, web[0])[0])) for web in WEB_ADDRESS.finditer(text)]


def pdf_name(raw):
    """What the bytes of a name in a PDF say."""
    if raw[:2] in (b"\xfe\xff", b"\xff\xfe"):
        return raw.decode("utf-16", "replace")
    # XML and many programs write UTF-8; any bytes can be read as Latin-1.
    name = strictly(raw, "utf-8-sig")
    return raw.decode("latin-1") if name is None else name


def to_look_at(content, texts, binary):
    """Whether a person has to look at it, because what it shows may not be among its letters."""
    if binary or PICTURE_OR_PACKED.match(content):
        return True
    # A mark may be chance, and then what follows reads as text with many control characters.
    marked = content.startswith(tuple(mark for mark, _ in MARKS))
    return marked and len(CONTROL.findall(texts[0])) * 10 > len(texts[0])


def decoded(content):
    """What the bytes say in every encoding they may be in, and whether they are no text at all."""
    for mark, encoding in MARKS:
        if content.startswith(mark):
            text = strictly(content, encoding)
            # A mark may be chance, so the rest is searched as well. What it says stays first.
            marked = content.decode(encoding, "replace") if text is None else text
            return [marked, *unmarked(content)[0]], text is None
    return unmarked(content)


def unmarked(content):
    text = strictly(content, "utf-8")
    if b"\0" not in content:
        if text is not None:
            return [text], False
        return [content.decode(name, "replace") for name in ("utf-8", *CHINESE, "utf-16-le", "utf-16-be")], False
    # Text without a mark, or inside programs and pictures, where Windows stores UTF-16 at either offset.
    # Wrong byte order gives text as well, of other characters, so all are searched.
    texts = [content.decode("utf-8", "replace")]
    texts += [content[at:].decode(name, "replace") for name in ("utf-16-le", "utf-16-be") for at in (0, 1)]
    binary = text is None
    # A zero byte says nothing about the text beside it, which may be in one of these.
    texts += [content.decode(name, "replace") for name in CHINESE]
    for name in UTF16_UTF32:
        strict = strictly(content, name)
        if not strict:
            continue
        if name.startswith("utf-32"):
            texts.append(strict)
        controls = len(CONTROL.findall(strict))
        # UTF-16 with a few colour codes or the like is still text. Zeros count: real text has none.
        if not controls or name.startswith("utf-16") and controls * 10 <= len(strict):
            binary = False
    return texts, binary


def pre_push(check, address, lines):
    """Git's own list on standard input: local name, local id, remote name, remote id."""
    git, looked = check.git, 0
    # Only what the place that is pushed to has right now is public there. What was fetched once may be stale,
    # or from another place. When it cannot be asked, only the ids that Git names count.
    listed = git.run("ls-remote", "--", address, check=False) or b""
    known = [line.split()[0].decode() for line in listed.splitlines()]
    # From the right: the local name may be an expression with spaces, and other names with wide ones.
    for _, new, name, old in (line.rsplit(" ", 3) for line in lines if line):
        if new == NO_COMMIT:
            continue
        check.allow(new)
        check.of_name(name, "", "a branch name")
        looked += check.pushed(new, [*known, old])
    return looked


def printable(text):
    """So that a name cannot end its line or turn it around, and forge what is printed."""
    return "".join(c if c.isprintable() else c.encode("unicode_escape").decode() for c in text)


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
    ways.add_parser("pre-push", help="as a Git hook").add_argument("address", help="of the remote that is pushed to")
    ways.add_parser("github", help="inside GitHub Actions")
    ways.add_parser("tree", help="every file of one commit").add_argument("commit", nargs="?", default="HEAD")
    ways.add_parser("history", help="every branch and tag, without the reviewed marks")
    asked = parser.parse_args()

    git = Git(asked.repository)
    git.folder = git.text("rev-parse", "--show-toplevel")
    check = Check(git)
    if asked.way == "pre-push":
        # Git writes the names in UTF-8, whatever the system's own encoding is.
        lines = sys.stdin.buffer.read().decode("utf-8", "surrogateescape").split("\n")
        looked = f"{pre_push(check, asked.address, lines)} new commits"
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
        print(f"public-check: look at it yourself, pictures and packed files cannot be read: {printable(path)}", file=sys.stderr)
    for rule, place in check.found:
        print(f"public-check: {rule}: {printable(place)}", file=sys.stderr)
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
