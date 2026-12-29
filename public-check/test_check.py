"""Each test makes a small repository and really runs the hook or the check in it."""

import codecs
import contextlib
import io
import json
import os
import shutil
import stat
import struct
import subprocess
import sys
import tempfile
import time
import tracemalloc
import unittest
import zipfile
import zlib
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import check  # noqa: E402

WORK = HERE.parent / "artifacts" / "public-check"
MINE = "1+someone@users.noreply.github.com"
# Made up here, and put together only when the tests run: neither has ever opened anything.
MADE_UP = "a1B2"
FIRST_LINE = " ".join(("-----BEGIN", "RSA", "PRIVATE", "KEY-----"))
SAMPLE = "_".join(("ghp", MADE_UP * 9))
# Put together here as well, so that the check does not stop on its own tests.
PERSON = "wang.xiaoming" + "@" + "somecompany.com"


def setUpModule():
    # A folder for this run alone, so that two runs at the same time do not meet.
    global RUN
    WORK.mkdir(parents=True, exist_ok=True)
    RUN = Path(tempfile.mkdtemp(dir=WORK))


def tearDownModule():
    # Git makes its objects read-only, and Windows does not remove such a file.
    for file in RUN.rglob("*"):
        if file.is_file() and not file.is_symlink():
            file.chmod(file.stat().st_mode | stat.S_IWUSR)
    shutil.rmtree(RUN, ignore_errors=True)


class Repository(unittest.TestCase):
    def setUp(self):
        self.place = RUN / self.id().rsplit(".", 1)[-1]
        shutil.rmtree(self.place, ignore_errors=True)
        self.repo, self.remote = self.place / "repo", self.place / "remote.git"
        self.repo.mkdir(parents=True)
        self.git("init", "-q", "--bare", "-b", "main", str(self.remote))
        self.git("init", "-q", "-b", "main")
        self.git("remote", "add", "origin", str(self.remote))
        self.commit({"README.md": "hello\n"})
        self.git("push", "-q", "origin", "main")
        self.hook = self.repo / ".git" / "hooks" / "pre-push"
        self.hook.parent.mkdir(exist_ok=True)
        # The hook as it is shipped, which looks for the check in the repository.
        shutil.copy(HERE.parent / ".githooks" / "pre-push", self.hook)
        self.hook.chmod(0o755)
        (self.repo / "public-check").mkdir()
        shutil.copy(HERE / "check.py", self.repo / "public-check")
        (self.repo / ".git" / "info" / "exclude").write_text("/public-check/\n")

    def environment(self, email=MINE, **more):
        clean = {k: v for k, v in os.environ.items() if not k.startswith(("GIT_", "GITHUB_", "FAST_"))}
        names = {f"GIT_{who}_{what}": value for who in ("AUTHOR", "COMMITTER") for what, value in (("NAME", "someone"), ("EMAIL", email))}
        # A check that nothing private is printed must not pass because the system's encoding wrote it another way.
        fixed = {"GIT_CONFIG_GLOBAL": os.devnull, "GIT_CONFIG_SYSTEM": os.devnull, "PYTHONUTF8": "1", "PYTHONIOENCODING": "utf-8"}
        return clean | names | fixed | more

    def git(self, *arguments, email=MINE, good=True, **more):
        done = subprocess.run(["git", *arguments], cwd=self.repo, capture_output=True, env=self.environment(email, **more))
        if good:
            self.assertEqual(done.returncode, 0, done.stderr.decode())
        return done

    def commit(self, files, message="change", **more):
        for name, content in files.items():
            file = self.repo / name
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(content if isinstance(content, bytes) else content.encode())
        self.git("add", "-A")
        self.git("commit", "-q", "--allow-empty", "-m", message, **more)
        return self.git("rev-parse", "HEAD").stdout.decode().strip()

    def push(self, *what, **more):
        done = self.git("push", "origin", *(what or ["HEAD"]), good=False, **more)
        return done.returncode, done.stderr.decode()

    def run_check(self, *arguments, **more):
        """Without the hook. Returns the exit code and what it said."""
        line = [sys.executable, str(HERE / "check.py"), *arguments]
        done = subprocess.run(line, cwd=self.repo, capture_output=True, text=True, encoding="utf-8", env=self.environment(**more))
        return done.returncode, done.stderr

    def back(self):
        self.git("reset", "-q", "--hard", "origin/main")

    @contextlib.contextmanager
    def undone(self):
        """The commits of one of several cases go again, also when it fails, so that the next one does not meet them.
        Also from the remote, where they are should a push have gone through that was to be refused."""
        there = ("--git-dir", str(self.remote))
        head = self.git("rev-parse", "HEAD").stdout.decode().strip()
        main = self.git(*there, "rev-parse", "main").stdout.decode().strip()
        try:
            yield
        finally:
            self.git("reset", "-q", "--hard", head)
            # Without a push, which the hook would read.
            self.git(*there, "update-ref", "refs/heads/main", main)
            self.git("update-ref", "refs/remotes/origin/main", main)

    def refused(self, rule, *what, **more):
        code, said = self.push(*what, **more)
        self.assertNotEqual(code, 0, said)
        self.assertIn(f"public-check: {rule}", said)
        return said

    def passes(self, *what, **more):
        code, said = self.push(*what, **more)
        self.assertEqual(code, 0, said)
        return said


class Push(Repository):
    def test_an_ordinary_change_passes(self):
        self.commit({"a.txt": "192.0.2.1 user@example.com \\\\server\\share C:\\Users\\Public 10.0.19041\n"})
        self.assertIn("WITHOUT the list of private terms", self.passes())

    def test_a_key_is_refused_and_not_shown(self):
        self.commit({"a.txt": f"one\n{FIRST_LINE}\n{SAMPLE}\n"})
        said = self.refused("secret: a.txt:2")
        self.assertIn("a.txt:3", said)
        self.assertNotIn(SAMPLE, said)

    def test_every_form_of_a_key_is_refused(self):
        forms = {
            "header": FIRST_LINE,
            "block": FIRST_LINE.replace("RSA ", "PGP ").replace("KEY", "KEY BLOCK"),
            "putty": "-".join(("PuTTY", "User", "Key", "File", "3")),
            "github": "_".join(("github", "pat", MADE_UP * 15)),
            "gitlab": "-".join(("glpat", MADE_UP * 5)),
            "amazon": "AKIA" + "A1B2" * 4,
            "google": "AIza" + "x" * 35,
            "model": "-".join(("sk", "ant", MADE_UP * 5)),
            "slack": "-".join(("xoxb", MADE_UP * 3)),
            "npm": "_".join(("npm", MADE_UP * 9)),
            "pypi": "-".join(("pypi", MADE_UP * 13)),
            "azure": "=".join(("Account" + "Key", MADE_UP * 10)),
        }
        self.commit({f"{name}.txt": form for name, form in forms.items()})
        for name in forms:
            self.refused(f"secret: {name}.txt:1")

    def test_a_key_that_a_later_commit_removed_is_refused(self):
        self.commit({"a.txt": SAMPLE})
        self.commit({"a.txt": "clean"})
        self.refused("secret: a.txt:1")

    def test_every_rule(self):
        cases = {
            "email": PERSON,
            "private-address": "192." + "168.3.7",
            "private-host": "files01." + "bank.cor" + "p",
            "home-folder": "/Us" + "ers/wang/notes and /c/Us" + "ers/wang and /mnt/c/Us" + "ers/wang",
            "project-link": "https://claude" + ".ai/code/project/abc",
        }
        for rule, text in cases.items():
            with self.subTest(rule), self.undone():
                self.commit({f"{rule}.txt": f"see {text} there"})
                self.refused(f"{rule}: {rule}.txt:1")
        self.commit({"b.txt": "C:\\\\Us" + "ers\\\\wang\\\\a"})
        self.refused("home-folder: b.txt:1")

    def test_a_private_mail_address_of_the_author_is_refused(self):
        self.commit({"a.txt": "a"}, email=PERSON)
        self.assertNotIn(PERSON, self.refused("commit-email: commit"))

    def raw_commit(self, change):
        """A commit as another program may write it."""
        raw = subprocess.run(["git", "cat-file", "commit", "HEAD"], cwd=self.repo, capture_output=True, check=True).stdout
        made = subprocess.run(
            ["git", "hash-object", "-t", "commit", "--literally", "-w", "--stdin"], cwd=self.repo, input=change(raw), capture_output=True, check=True
        )
        self.git("reset", "-q", "--hard", made.stdout.decode().strip())

    def test_an_author_line_of_another_shape_is_refused(self):
        self.commit({"a.txt": "a"})
        self.raw_commit(lambda raw: raw.replace(b"> ", b"> x", 1))
        code, said = self.run_check("history")
        self.assertEqual(code, 1)
        self.assertIn("public-check: commit-email: commit", said)

    def test_a_message_in_another_encoding(self):
        self.commit({"a.txt": "a"}, message="mark")
        self.raw_commit(lambda raw: raw.replace(b"mark", "本公司是某某銀行".encode("cp950")))
        self.refused("private-term 1: commit", FAST_PRIVATE_TERMS="某某銀行")

    def test_a_tag_that_was_merged(self):
        """Git keeps a signed tag whole in the commit that merges it."""
        self.commit({"a.txt": "a"})
        tag = f"object {'1' * 40}\ntype commit\ntag v1\ntagger someone <{MINE}> 1 +0000\n\n{SAMPLE}"
        self.raw_commit(lambda raw: raw.replace(b"\n\n", b"\nmergetag " + tag.replace("\n", "\n ").encode() + b"\n\n", 1))
        self.refused("secret: tag in commit")

    def test_two_addresses_in_one_line(self):
        self.commit({"a.txt": "a"})
        self.raw_commit(lambda raw: raw.replace(b"\nauthor someone <", f"\nauthor someone <{PERSON}> <".encode(), 1))
        code, said = self.run_check("history")
        self.assertIn("public-check: commit-email: commit", said)

    def test_the_name_of_the_author_is_read(self):
        self.commit({"a.txt": "a"}, GIT_AUTHOR_NAME=PERSON)
        self.assertNotIn(PERSON, self.refused("email: commit"))

    def test_every_other_header_is_read(self):
        for header in ("x-note", "encoding", "gpgsig"):
            with self.subTest(header), self.undone():
                self.commit({"a.txt": header})
                self.raw_commit(lambda raw: raw.replace(b"\n\n", f"\n{header} one\n {PERSON}\n\n".encode(), 1))
                self.refused("email: commit")

    def test_the_letters_of_a_signature_are_no_words(self):
        """They are chance, and a private term has no exception."""
        letters = "a" * 30 + "bAcmeQ" + "c" * 28
        for comment, fine in (("none", True), ("by Acme", False)):
            with self.subTest(comment), self.undone():
                self.commit({"a.txt": comment})
                signature = f"gpgsig -----BEGIN PGP SIGNATURE-----\n Comment: {comment}\n \n {letters}\n -----END PGP SIGNATURE-----"
                self.raw_commit(lambda raw: raw.replace(b"\n\n", f"\n{signature}\n\n".encode(), 1))
                (self.passes if fine else lambda **more: self.refused("private-term 1: commit", **more))(FAST_PRIVATE_TERMS="Acme")

    def test_the_letters_of_a_signature_of_a_tag_are_no_words(self):
        letters = "A" * 30 + "+acme+" + "A" * 30
        more = {"FAST_PRIVATE_TERMS": "acme"}
        head = self.git("rev-parse", "HEAD").stdout.decode().strip()

        def tag(message, kind="PGP SIGNATURE", comment="x", after=""):
            block = f"-----BEGIN {kind}-----\nComment: {comment}\n\n{letters}\n-----END {kind}-----\n"
            return f"object {head}\ntype commit\ntag v1\ntagger someone <{MINE}> 0 +0000\n\n{message}\n{block}{after}"

        def cases():
            yield "passes", tag("release")
            yield "passes", tag("release", "SSH SIGNATURE")
            yield "passes", tag("release", "SIGNED MESSAGE")
            yield "message", tag("acme")
            yield "comment", tag("release", comment="acme")
            # Only the block that ends a tag is its signature.
            yield "not last", tag("release", after=f"{letters}\n")

        for number, (case, text) in enumerate(cases()):
            with self.subTest("tag", case=case, number=number):
                made = subprocess.run(["git", "mktag"], cwd=self.repo, input=text.encode(), capture_output=True, check=True, env=self.environment())
                self.git("update-ref", "refs/tags/v1", made.stdout.decode().strip())
                if case == "passes":
                    self.passes("v1", **more)
                    self.git("--git-dir", str(self.remote), "update-ref", "-d", "refs/tags/v1")
                else:
                    self.refused("private-term 1: tag", "v1", **more)
            with self.subTest("mergetag", case=case, number=number), self.undone():
                self.commit({f"{number}.txt": "a"})
                merged = "\nmergetag " + text.rstrip("\n").replace("\n", "\n ") + "\n\n"
                self.raw_commit(lambda raw: raw.replace(b"\n\n", merged.encode(), 1))
                if case == "passes":
                    self.passes(**more)
                else:
                    self.refused("private-term 1: tag in commit", **more)
        # A commit has its signature in a header, so such a block in its message is text.
        self.commit({"b.txt": "b"}, message=f"-----BEGIN PGP SIGNATURE-----\n{letters}\n-----END PGP SIGNATURE-----")
        self.refused("private-term 1: commit", **more)

    def test_the_names_in_a_tagged_tree(self):
        blob = self.git("rev-parse", "HEAD:README.md").stdout.decode().strip()
        made = subprocess.run(["git", "mktree"], cwd=self.repo, capture_output=True, check=True, input=f"100644 blob {blob}\tto {PERSON}.txt\n".encode())
        self.git("tag", "-a", "v1", "-m", "m", made.stdout.decode().strip())
        self.assertNotIn(PERSON, self.refused("email: a file name in", "v1"))

    def test_a_commit_message_is_read(self):
        self.commit({}, message=f"fix\n\nasked by {PERSON}")
        self.refused("email: commit")

    def test_a_tag_is_read(self):
        self.git("tag", "-a", "v1", "-m", SAMPLE)
        self.refused("secret: tag", "v1")

    def test_another_branch_that_is_already_there_is_not_read_again(self):
        self.hook.chmod(0o644)
        self.commit({"a.txt": SAMPLE})
        self.git("push", "-q", "origin", "HEAD:old")
        self.git("fetch", "-q")
        self.hook.chmod(0o755)
        self.commit({"b.txt": "clean"})
        self.passes("HEAD:new")

    def test_what_another_remote_has_is_not_public(self):
        """The other one may be private."""
        self.hook.chmod(0o644)
        other = self.place / "other.git"
        self.git("init", "-q", "--bare", "-b", "main", str(other))
        self.git("remote", "add", "other", str(other))
        self.commit({"a.txt": SAMPLE})
        self.git("push", "-q", "other", "main")
        self.hook.chmod(0o755)
        self.refused("secret: a.txt:1")
        # The address is asked what it has, and it never got that commit.
        done = self.git("push", str(self.remote), "HEAD:new", good=False)
        self.assertIn("public-check: secret: a.txt:1", done.stderr.decode())

    def test_what_the_address_no_longer_has_is_not_public(self):
        """What was fetched before says nothing about the place that is pushed to now."""
        self.hook.chmod(0o644)
        self.commit({"a.txt": SAMPLE})
        self.git("push", "-q", "origin", "main")
        empty = self.place / "empty.git"
        self.git("init", "-q", "--bare", "-b", "main", str(empty))
        self.git("remote", "set-url", "origin", str(empty))
        self.hook.chmod(0o755)
        self.refused("secret: a.txt:1")

    def test_an_address_that_cannot_be_asked(self):
        """Only what Git says is there counts then, not what was fetched once."""
        old = self.commit({"a.txt": SAMPLE})
        self.git("update-ref", "refs/remotes/origin/main", old)
        new = self.commit({"b.txt": "clean"})

        def asked(there):
            line = [sys.executable, str(HERE / "check.py"), "pre-push", str(self.place / "none.git")]
            given = f"refs/heads/main {new} refs/heads/main {there}\n"
            return subprocess.run(line, cwd=self.repo, input=given, capture_output=True, text=True, encoding="utf-8", env=self.environment()).returncode

        self.assertEqual(asked("0" * 40), 1)
        self.assertEqual(asked(old), 0)

    def test_the_hook_takes_one_or_two_arguments(self):
        def hook(*arguments, cwd=self.repo, given="", **more):
            line = ["sh", str(self.hook), *arguments]
            done = subprocess.run(line, cwd=cwd, input=given, capture_output=True, text=True, encoding="utf-8", env=self.environment(**more))
            return done.returncode, done.stderr

        for arguments in ((), ("a", "b", "c")):
            code, said = hook(*arguments)
            self.assertEqual(code, 1, said)
            self.assertIn("public-check: the hook takes", said)
            self.assertNotIn("unbound", said)
        outside = self.place / "outside"
        outside.mkdir()
        # The folder for these tests lies inside a repository, so Git must not look above it.
        code, said = hook("tree", cwd=outside, GIT_CEILING_DIRECTORIES=str(self.place))
        self.assertEqual(code, 1, said)
        self.assertIn("public-check: run this inside a Git repository", said)
        # One argument is passed on; with two, Git's list on standard input arrives.
        self.assertEqual(hook("tree")[0], 0)
        new = self.commit({"a.txt": SAMPLE})
        code, said = hook("origin", str(self.remote), given=f"refs/heads/main {new} refs/heads/main {'0' * 40}\n")
        self.assertEqual(code, 1, said)
        self.assertIn("public-check: secret: a.txt:1", said)

    def stand_ins(self, **scripts):
        """Programs that are found before the real ones."""
        place = self.place / "stand-ins"
        place.mkdir()
        for name, script in scripts.items():
            (place / name).write_text(f"#!/bin/sh\n{script}\n", newline="\n")
            (place / name).chmod(0o755)
        return {"PATH": f"{place}{os.pathsep}{os.environ['PATH']}"}

    def test_the_hook_passes_over_a_python3_that_fails(self):
        path = self.stand_ins(python3="exit 9", python=f'echo "the other one" >&2\nexec \'{Path(sys.executable).as_posix()}\' "$@"')
        self.commit({"a.txt": "clean"})
        self.assertIn("the other one", self.passes(**path))
        self.commit({"a.txt": SAMPLE})
        self.refused("secret: a.txt:1", **path)

    def test_the_hook_prints_nothing_while_it_looks_for_python(self):
        path = self.stand_ins(python3="echo noise; exit 9", python=f'exec \'{Path(sys.executable).as_posix()}\' "$@"')
        line = ["sh", str(self.hook), "tree"]
        done = subprocess.run(line, cwd=self.repo, capture_output=True, text=True, encoding="utf-8", env=self.environment(**path))
        self.assertEqual((done.returncode, done.stdout), (0, ""), done.stderr)

    def test_the_hook_refuses_without_python_3(self):
        # Python 2 answers the question about its version with 1.
        path = self.stand_ins(python3="exit 1", python="exit 1")
        done = subprocess.run(["sh", str(self.hook), "tree"], cwd=self.repo, capture_output=True, text=True, encoding="utf-8", env=self.environment(**path))
        self.assertEqual(done.returncode, 1, done.stderr)
        self.assertIn("public-check: needs Python 3", done.stderr)

    def test_the_shipped_exceptions_for_addresses_are_narrow(self):
        allow = (HERE.parent / ".public-check-allow").read_bytes()
        # A domain that the licence does name, and one that nothing here does.
        listed = "someone.else" + "@" + "arm.com"
        notices, paths = "ocr/licenses/onnxruntime-NOTICES.txt", "protocol/cases/paths.json"
        self.commit({".public-check-allow": allow, notices: listed})
        self.assertEqual(self.run_check("tree")[0], 0)
        for file, address in ((notices, PERSON), (paths, PERSON), (paths, listed), ("ocr/licenses/other.txt", listed)):
            with self.subTest(file, address=address):
                self.commit({file: address})
                try:
                    code, said = self.run_check("tree")
                    self.assertEqual(code, 1, said)
                    self.assertIn(f"public-check: email: {file}:1", said)
                finally:
                    self.back()
                    self.commit({".public-check-allow": allow})

    def test_the_shipped_hook_can_run(self):
        listed = subprocess.run(["git", "-C", str(HERE.parent), "ls-files", "-s", ".githooks/pre-push"], capture_output=True, text=True, encoding="utf-8")
        self.assertTrue(listed.stdout.startswith("100755 "), listed.stdout)

    def test_what_a_merge_changes_is_read(self):
        self.git("checkout", "-q", "-b", "side")
        self.commit({"b.txt": "b"})
        self.git("checkout", "-q", "main")
        self.commit({"c.txt": "c"})
        self.git("merge", "-q", "--no-commit", "side")
        self.commit({"b.txt": SAMPLE}, message="merge")
        self.refused("secret: b.txt:1")

    def test_file_names(self):
        for name in ("office.pfx", "hosts.rdp", "a/.env", "private-terms.txt"):
            with self.subTest(name), self.undone():
                self.commit({name: "x"})
                self.refused(f"file-name: {name}")

    def test_a_file_name_is_read_like_text(self):
        self.commit({f"to {PERSON}.txt": "x"})
        self.assertNotIn(PERSON, self.refused("email: a file name in commit"))
        self.back()
        # The name goes on after the line end, and what the file is shows only there.
        self.commit({"a\nb.docx": "no zip"})
        said = self.refused("unreadable: a\\nb.docx")
        self.assertNotIn("a\nb.docx", said)

    def test_a_file_is_read_under_each_of_its_names(self):
        self.commit({"a.bin": "no zip", "b.docx": "no zip"})
        self.refused("unreadable: b.docx")

    def test_the_target_of_a_link(self):
        (self.repo / "link").symlink_to("/ho" + "me/wang/notes")
        self.commit({})
        self.refused("home-folder: link:1")

    def test_deleting_a_branch_passes(self):
        self.passes("HEAD:other")
        self.passes(":other")

    def test_big5_and_utf16(self):
        terms = {"FAST_PRIVATE_TERMS": "某某銀行"}
        for code in ("cp950", "utf-16", "utf-16-le", "utf-16-be", "utf-32", "utf-32-le", "utf-32-be"):
            for end in ("", "\r\n"):
                with self.subTest(code, end=end), self.undone():
                    self.commit({"a.txt": f"本公司是某某銀行。{end}".encode(code)})
                    self.refused("private-term 1: a.txt:1", **terms)

    def test_a_mark_by_chance(self):
        """It fits as UTF-16, and what follows is something else."""
        content = b"\xff\xfe\xfd\0\0\x80" + PERSON.encode() + b"\n"
        self.commit({"a.bin": content + b"\n" * (len(content) % 2)})
        self.refused("email: a.bin:")

    def test_an_address_in_every_encoding(self):
        for code in ("utf-16", "utf-16-le", "utf-16-be", "utf-32"):
            with self.subTest(code), self.undone():
                self.commit({"a.txt": f"寄給 {PERSON}\n".encode(code)})
                self.refused("email: a.txt:1")
        self.commit({"a.txt": f"a\0b {PERSON}\n"})
        self.refused("email: a.txt:1")

    def test_utf16_with_a_control_character(self):
        for code in ("utf-16-le", "utf-16-be"):
            with self.subTest(code), self.undone():
                self.commit({"a.txt": f"a\x1b\n寄給 {PERSON}".encode(code)})
                self.refused("email: a.txt:")

    def test_a_mark_that_does_not_fit(self):
        self.commit({"a.txt": codecs.BOM_UTF16_LE + f"{SAMPLE}\n".encode() + b"x" * (len(SAMPLE) % 2)})
        said = self.refused("secret: a.txt:1")
        self.assertIn("look at it yourself", said)
        self.back()
        # What the mark says is still read as text, addresses too.
        self.commit({"a.txt": codecs.BOM_UTF16_LE + f"{PERSON} ".encode("utf-16-le") + b"x"})
        self.refused("email: a.txt:1")

    def test_the_replacement_character_is_still_utf8(self):
        text = "不信任\n\ufffd"
        self.assertIn("涓", text.encode().decode("gb18030", "replace"))
        self.commit({"a.txt": text})
        self.passes(FAST_PRIVATE_TERMS="涓")

    def terms_beside(self, folder, term="Zorblax"):
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "private-terms.txt").write_text(f"{term}\n", "utf-8")

    def tree_of(self, folder, *arguments, term="Zorblax"):
        """The check of one commit, run in another folder. It never says the word it looked for."""
        line = [sys.executable, str(HERE / "check.py"), "tree", *arguments]
        done = subprocess.run(line, cwd=folder, capture_output=True, text=True, encoding="utf-8", env=self.environment())
        self.assertNotIn(term, done.stdout + done.stderr)
        return done.returncode, done.stderr

    def push_from(self, folder, **more):
        """A real push with the hook from another work tree, which gets its own copy of the check."""
        (folder / "public-check").mkdir()
        shutil.copy(HERE / "check.py", folder / "public-check")
        (folder / "a.txt").write_text("for Zorblax\n", "utf-8")
        for arguments in (("add", "a.txt"), ("commit", "-q", "-m", "change")):
            done = subprocess.run(["git", *arguments], cwd=folder, capture_output=True, env=self.environment())
            self.assertEqual(done.returncode, 0, done.stderr.decode())
        line = ["git", *more.get("options", ()), "push", "origin", "HEAD:from-there"]
        done = subprocess.run(line, cwd=folder, capture_output=True, text=True, encoding="utf-8", env=self.environment())
        self.assertNotEqual(done.returncode, 0, done.stderr)
        self.assertIn("public-check: private-term 1: a.txt:1", done.stderr)
        self.assertNotIn("Zorblax", done.stderr)

    def test_the_list_beside_the_repository(self):
        self.terms_beside(self.place)
        self.commit({"a.txt": "for Zorblax\n"})
        said = self.refused("private-term 1: a.txt:1")
        self.assertNotIn("Zorblax", said)

    def test_the_list_is_found_from_a_linked_work_tree(self):
        self.terms_beside(self.place)
        linked = self.place / "far away" / "linked tree"
        self.git("worktree", "add", "-q", "-b", "linked", str(linked))
        self.push_from(linked)

    def test_the_list_beside_the_work_tree_comes_first(self):
        self.terms_beside(self.place, "nothing-here")
        linked = self.place / "far away" / "linked tree"
        self.git("worktree", "add", "-q", "-b", "linked", str(linked))
        self.terms_beside(linked.parent)
        self.push_from(linked)

    def test_the_list_is_found_from_a_submodule(self):
        area = self.place / "another area"
        self.terms_beside(area)
        above = area / "the super project"
        above.mkdir()

        def there(*arguments):
            done = subprocess.run(["git", *arguments], cwd=above, capture_output=True, env=self.environment())
            self.assertEqual(done.returncode, 0, done.stderr.decode())

        there("init", "-q", "-b", "main")
        there("-c", "protocol.file.allow=always", "submodule", "add", "-q", str(self.remote), "the sub")
        self.push_from(above / "the sub", options=("-c", f"core.hooksPath={self.hook.parent}"))

    def test_a_work_tree_of_a_bare_repository(self):
        """There is no main work tree, so what lies beside the bare repository is not the list."""
        self.terms_beside(self.place)
        linked = self.place / "far away" / "linked tree"
        self.git("--git-dir", str(self.remote), "worktree", "add", "-q", str(linked), "main")
        code, said = self.tree_of(linked)
        self.assertEqual(code, 0, said)
        self.assertIn("WITHOUT the list of private terms", said)

    def test_a_branch_without_the_hook(self):
        """Git runs no hook that is not there; the way that the README gives still checks."""
        shipped = self.repo / ".githooks" / "pre-push"
        shipped.parent.mkdir()
        shutil.copy(HERE.parent / ".githooks" / "pre-push", shipped)
        shipped.chmod(0o755)
        self.git("add", "-f", ".githooks/pre-push", "public-check/check.py")
        self.git("commit", "-q", "-m", "the check")
        self.git("push", "-q", "origin", "main")
        self.git("config", "core.hooksPath", ".githooks")
        self.git("checkout", "-q", "-b", "old", "main~1")
        self.commit({"a.txt": SAMPLE})
        self.passes("HEAD:old")
        code = subprocess.run(["git", "show", "origin/main:public-check/check.py"], cwd=self.repo, capture_output=True, check=True).stdout
        done = subprocess.run([sys.executable, "-", "history"], cwd=self.repo, input=code, capture_output=True, env=self.environment())
        self.assertEqual(done.returncode, 1, done.stderr.decode())
        self.assertIn(b"public-check: secret: a.txt:1", done.stderr)

    def test_a_number_beside_a_term(self):
        for term, found, not_found in (
            ("Acme", ("Acme2", "ACME2", "acme2024", "2acme", "2Acme", "x2ACME9"), ("Acmex", "xacme", "ACMES")),
            ("Acme1", ("Acme1Client", "ACME1Client", "2Acme1", "Acme1client"), ("xacme1", "Acme12")),
            ("acme2", ("acme2client", "ACME2CLIENT", "x2acme2y"), ("xacme2", "acme23")),
            ("1Acme", ("x1Acme", "X1ACME"), ("1Acmex", "21Acme")),
            # Three letters stay whole words only.
            ("Abc", ("Abc", "an abc."), ("Abc2", "2abc", "ABC2", "xAbc")),
        ):
            pattern = check.term_pattern(term)
            for text in found:
                with self.subTest(term, text=text):
                    self.assertTrue(pattern.search(text))
            for text in not_found:
                with self.subTest(term, text=text):
                    self.assertFalse(pattern.search(text))

    def test_escapes_in_a_text(self):
        terms = {"FAST_PRIVATE_TERMS": "某某銀行\n𠀋田商事"}
        written = "".join(f"\\u{ord(c):04x}" for c in "某某銀行")
        cases = {
            "four.json": written,
            "braced.rs": "".join(f"\\u{{{ord(c):X}}}" for c in "某某銀行"),
            "pair.json": "\\ud840\\udc0b田商事",
            "long.py": "\\U0002000b田商事",
            "markup.axaml": "".join(f"&#x{ord(c):x};" for c in "某某") + "".join(f"&#{ord(c)};" for c in "銀行"),
        }
        for name, text in cases.items():
            with self.subTest(name), self.undone():
                # The escaped line ends before the word move it to no other line.
                self.commit({name: f"one\n\\u000a\\u000a&#10;{text}\n"})
                said = self.refused("private-term", **terms)
                self.assertIn(f"{name}:2", said)
                self.assertNotIn(f"{name}:3", said)
                self.assertNotIn("某某", said)
        name, host = PERSON.split("@")
        self.commit({"mail.json": f"{name}\\u0040{host}\n"})
        self.refused("email: mail.json:1")

    def test_what_is_no_escape_passes(self):
        self.commit({"a.txt": "\\ud800 \\u{110000} \\UFFFFFFFF &#99999999; \\udc0b\n"})
        self.passes(FAST_PRIVATE_TERMS="某某銀行")

    def test_comments_and_instructions_inside_office_files(self):
        term, (name, host) = "某某銀行", PERSON.split("@")
        cases = {
            "comment": (f"<a>\n<!-- {term} --></a>", "private-term 1"),
            "instruction": (f"<?note {term}?><a/>", "private-term 1"),
            "address": (f"<a><!-- {PERSON} --></a>", "email"),
            "key": (f"<a><?note {SAMPLE} ?></a>", "secret"),
            "split inside": ("<a><!-- <t>某某</t><t>銀行</t> --></a>", "private-term 1"),
            "split by a comment": ("<a><t>某某</t><!-- 1 > 0 --><t>銀行</t></a>", "private-term 1"),
            "split by an instruction": ("<a><t>某某</t><?x a>b?><t>銀行</t></a>", "private-term 1"),
            "escaped": (f"<a><!-- {name}&#64;{host} --></a>", "email"),
        }
        for case, (text, rule) in cases.items():
            with self.subTest(case), self.undone():
                with zipfile.ZipFile(self.repo / "a.docx", "w", zipfile.ZIP_DEFLATED) as out:
                    out.writestr("word/document.xml", text)
                self.commit({})
                said = self.refused(f"{rule}: a.docx!word/document.xml", FAST_PRIVATE_TERMS=term)
                self.assertNotIn(term, said)
                self.assertNotIn(PERSON, said)

    def test_openings_without_an_end_take_no_time(self):
        start = time.monotonic()
        check.asides("<!--" * 200_000 + "<?" * 200_000)
        self.assertLess(time.monotonic() - start, 5)

    def test_many_refs_of_the_remote_take_no_more_of_git(self):
        head = self.git("rev-parse", "HEAD").stdout.decode().strip()
        new = self.commit({"a.txt": SAMPLE})
        line = f"refs/heads/main {new} refs/heads/main {head}"
        run = check.Git.run

        def asked():
            calls = []

            def counted(git, *arguments, **more):
                calls.append(arguments[0])
                return run(git, *arguments, **more)

            with mock.patch.dict(os.environ, self.environment(), clear=True), mock.patch.object(check.Git, "run", counted):
                looked = check.Check(check.Git(str(self.repo)))
                self.assertEqual(check.pre_push(looked, str(self.remote), [line]), 1)
            self.assertIn(("secret", "a.txt:1"), looked.found)
            return len(calls)

        few = asked()
        # Half of them name commits that are not here.
        made = "".join(f"create refs/heads/many-{n} {head}\n" for n in range(100))
        subprocess.run(["git", "--git-dir", str(self.remote), "update-ref", "--stdin"], input=made.encode(), check=True, env=self.environment())
        for n in range(100):
            (self.remote / "refs" / "heads" / f"gone-{n}").write_text(f"{n + 1:040x}\n", newline="\n")
        self.assertEqual(asked(), few)

    def test_office_files(self):
        def package(name, parts):
            file = self.repo / name
            with zipfile.ZipFile(file, "w", zipfile.ZIP_DEFLATED) as out:
                for part, text in parts.items():
                    out.writestr(part, text)

        package("person.docx", {"docProps/core.xml": "<a><dc:creator>王小明</dc:creator></a>"})
        self.commit({})
        self.refused("author: person.docx")
        self.back()
        package("term.docx", {"word/document.xml": "<w:t>某某</w:t></w:r><w:r><w:t>銀行</w:t>"})
        self.commit({})
        self.refused("private-term 1: term.docx", FAST_PRIVATE_TERMS="某某銀行")
        self.back()
        self.commit({"broken.docx": "no zip"})
        self.refused("unreadable: broken.docx")
        self.back()

        # Bytes that no longer unpack.
        package("bad.docx", {"word/document.xml": "text " * 1000})
        raw = bytearray((self.repo / "bad.docx").read_bytes())
        at = raw.index(b"document.xml") + len("document.xml")
        raw[at : at + 8] = b"\xff" * 8
        self.commit({"bad.docx": bytes(raw)})
        self.refused("unreadable: bad.docx")
        self.back()

        people = {
            "a.docx": ("word/people.xml", '<w15:person w15:author="王小明"/>'),
            "b.xlsx": ("xl/persons/person.xml", '<person displayName="王小明" id="{1}"/>'),
            "c.pptx": ("ppt/commentAuthors.xml", '<p:cmAuthor id="1" name="王小明"/>'),
            "d.ppsx": ("ppt/authors.xml", "<p188:author id='1' name='王小明'/>"),
            "e.dotm": ("docProps/core.xml", "<cp:lastModifiedBy>王小明</cp:lastModifiedBy>"),
            "f.odt": ("meta.xml", "<meta:initial-creator>王小明</meta:initial-creator>"),
            "g.xlsb": ("docProps/app.xml", "<Manager>&#29579;小明</Manager>"),
        }
        for name, (part, text) in people.items():
            package(name, {part: text})
        package("table.xlsx", {"xl/tables/table1.xml": '<table name="t" displayName="Table1"/>'})
        self.commit({})
        said = self.refused("author: a.docx")
        for name in people:
            self.assertIn(f"public-check: author: {name}\n", said)
        self.assertNotIn("table.xlsx", said)
        self.back()

        package("link.docx", {"word/_rels/document.xml.rels": f'<a Target="mailto:{PERSON}"/>'})
        package("code.docx", {"word/document.xml": f"<w:t>{PERSON.replace('@', '&#64;')}</w:t>"})
        package("inner.xlsx", {"xl/a.xml": f"<t>{PERSON}</t>"})
        package("outer.docx", {"word/embeddings/book.xlsx": (self.repo / "inner.xlsx").read_bytes()})
        (self.repo / "inner.xlsx").unlink()
        self.commit({})
        said = self.refused("email: link.docx")
        self.assertIn("email: code.docx", said)
        self.assertIn("email: outer.docx!word/embeddings/book.xlsx", said)

    def package(self, name, parts):
        with zipfile.ZipFile(self.repo / name, "w", zipfile.ZIP_DEFLATED) as out:
            for part, text in parts.items():
                out.writestr(part, text)

    def test_office_authors_in_other_shapes(self):
        parts = {
            "a.docx": ("docProps/core.xml", '<dc:creator xmlns:dc="x">王小明</dc:creator>'),
            "b.xlsx": ("docProps/app.xml", "<Company >王小明</Company>"),
            "c.docx": ("docProps/core.xml", "<dc:creator><![CDATA[王小明]]></dc:creator>"),
            "d.odg": ("meta.xml", "<meta:initial-creator>王小明</meta:initial-creator>"),
            "e.ott": ("meta.xml", "<dc:creator>王小明</dc:creator>"),
            "f.ots": ("meta.xml", "<dc:creator>王小明</dc:creator>"),
            "g.otp": ("meta.xml", "<dc:creator>王小明</dc:creator>"),
            "h.vsdx": ("docProps/core.xml", "<dc:creator>王小明</dc:creator>"),
            "i.vsdm": ("docProps/core.xml", "<dc:creator>王小明</dc:creator>"),
        }
        for name, (part, text) in parts.items():
            self.package(name, {part: text})
        self.commit({})
        said = self.refused("author: a.docx")
        for name in parts:
            self.assertIn(f"public-check: author: {name}\n", said)

    def test_office_attributes_in_other_shapes(self):
        """XML allows `>` in a value and spaces beside the equals sign."""
        parts = {
            "a.docx": ("word/comments.xml", '<w:comment w:author = "王小明"/>'),
            "b.docx": ("word/comments.xml", '<w:comment w:author="a>王小明"/>'),
            "c.xlsx": ("xl/persons/person.xml", '<person id="a>b" displayName\n=\n"王小明"/>'),
            "d.pptx": ("ppt/commentAuthors.xml", '<p:cmAuthor x=\'>\' name = \'王小明\'/>'),
            "e.docx": ("docProps/core.xml", '<dc:creator x=">">王小明</dc:creator>'),
        }
        for name, (part, text) in parts.items():
            self.package(name, {part: text})
        self.commit({".public-check-allow": "author e.docx 王小明\n"})
        said = self.refused("author: a.docx")
        for name in list(parts)[:-1]:
            self.assertIn(f"public-check: author: {name}\n", said)
        # The name is read whole and alone, so that an exception for it still holds.
        self.assertNotIn("author: e.docx", said)

    def test_office_properties_under_any_prefix(self):
        fields = ("creator", "initial-creator", "lastModifiedBy", "Company", "Manager")
        parts = {}
        for number, field in enumerate(fields):
            parts[f"a{number}.docx"] = ("docProps/core.xml", f"<a:{field}>王小明</a:{field}>")
            parts[f"b{number}.docx"] = ("docProps/app.xml", f'<{field} x="1">王小明</{field}>')
            parts[f"c{number}.odt"] = ("meta.xml", f"<x.y-z:{field}>王小明</x.y-z:{field}>")
        parts["d.xlsx"] = ("xl/comments1.xml", "<x.y:author>王小明</x.y:author>")
        parts["e.pptx"] = ("ppt/commentAuthors.xml", '<x.y:cmAuthor name="王小明"/>')
        for name, (part, text) in parts.items():
            self.package(name, {part: text})
        # In the content of a document such a name may mean anything.
        self.package("content.docx", {"word/document.xml": "<m:Manager>王小明</m:Manager><creator>王小明</creator>"})
        self.commit({})
        said = self.refused("author: a0.docx")
        for name in parts:
            self.assertIn(f"public-check: author: {name}\n", said)
        self.assertNotIn("content.docx", said)

    def test_the_letters_of_an_author_in_the_text_name_nobody(self):
        forms = {
            "text": '<w:t>author = "x" and userName="y"</w:t>',
            "escaped": '<w:t>&lt;w:comment author="x"&gt;</w:t>',
            "section": '<w:t><![CDATA[author="x"]]></w:t>',
            "tag in a section": '<w:t><![CDATA[<a author="x">]]></w:t>',
            "value": """<a descr='author="x"'/>""",
        }
        for number, form in enumerate(forms.values()):
            self.package(f"{number}.docx", {"word/document.xml": form})
        self.commit({})
        self.passes()
        self.package("revisions.xlsx", {"xl/revisions/revisionHeaders.xml": '<header userName="王小明"/>'})
        self.commit({})
        self.refused("author: revisions.xlsx")

    def test_the_names_and_namespaces_of_office_xml(self):
        name, host = PERSON.split("@")
        cases = {
            "namespace": ('<a xmlns:p="urn:{}:x"/>', "private-term 1", "Zorblax"),
            "default namespace": ('<a xmlns="http://ns/{}"/>', "private-term 1", "Zorblax"),
            "element": ("<a><{}/></a>", "private-term 1", "Zorblax"),
            "end of an element": ("<a></{}>", "private-term 1", "Zorblax"),
            "prefix": ('<{}:a b="1"/>', "private-term 1", "Zorblax"),
            "attribute": ('<a {}="1"/>', "private-term 1", "Zorblax"),
            "address": (f'<a xmlns="mailto:{name}&#64;{host}"/>', "email", ""),
            "host": ('<a xmlns="http://' + HOST + '/ns"/>', "private-host", ""),
        }
        for case, (form, rule, term) in cases.items():
            with self.subTest(case), self.undone():
                self.package("a.docx", {"word/document.xml": form.replace("{}", term)})
                self.commit({})
                said = self.refused(f"{rule}: a.docx!word/document.xml:1", FAST_PRIVATE_TERMS=term)
                self.assertNotIn("Zorblax", said)
                self.assertEqual(said.count(f"public-check: {rule}"), 1, said)
        # The line is that of the tag, and what another search has found is not said again.
        self.package("a.docx", {"word/document.xml": '<a\n b="Zorblax">\n<c>\n</c><Zorblax/></a>'})
        self.commit({})
        said = self.refused("private-term 1: a.docx!word/document.xml:4", FAST_PRIVATE_TERMS="Zorblax")
        self.assertEqual(said.count("public-check: private-term"), 2, said)
        self.back()
        usual = (
            '<?xml version="1.0"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" '
            'xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:o="urn:schemas-microsoft-com:office:office" '
            'xmlns:x="urn:oasis:names:tc:opendocument:xmlns:office:1.0"><w:body/></w:document>'
        )
        self.package("a.docx", {"word/document.xml": usual})
        self.commit({})
        self.passes(FAST_PRIVATE_TERMS="Zorblax")

    def test_a_name_that_ends_in_a_space(self):
        """It is the last that Git lists. Made without a work tree, as not every system has such a file."""
        blob = subprocess.run(["git", "hash-object", "-w", "--stdin"], cwd=self.repo, input=SAMPLE.encode(), capture_output=True, check=True)
        entry = f"100644 blob {blob.stdout.decode().strip()}\tzz \n".encode()
        tree = subprocess.run(["git", "mktree"], cwd=self.repo, input=entry, capture_output=True, check=True)
        made = self.git("commit-tree", "-p", "HEAD", "-m", "m", tree.stdout.decode().strip()).stdout.decode().strip()
        said = self.refused("secret: zz :1", f"{made}:refs/heads/new")
        self.assertNotIn("secret: zz:1", said)

    @unittest.skipIf(os.name == "nt", "Windows has no folder whose name ends in a space")
    def test_a_folder_that_ends_in_a_space(self):
        self.repo = self.repo.rename(self.place / "repo ")
        code, said = self.run_check("tree")
        self.assertEqual(code, 0, said)

    def test_office_values_in_other_shapes(self):
        cases = {
            "space": '<a Target = "{}"/>',
            "after": '<a descr="a>{}"/>',
            "before": '<a descr="{}>b"/>',
            "escaped": '<a descr="{}&gt;b"/>',
            "split": '<w:r a="x>y"><w:t>{}</w:t></w:r>',
        }
        for case, form in cases.items():
            for rule, value, terms in (("private-term 1", "某某銀行", "某某銀行"), ("email", PERSON, ""), ("secret", SAMPLE, "")):
                with self.subTest(case, rule=rule), self.undone():
                    self.package("a.docx", {"word/document.xml": form.format(value)})
                    self.commit({})
                    self.refused(f"{rule}: a.docx!word/document.xml", FAST_PRIVATE_TERMS=terms)
        # A word over two elements is still one word.
        self.package("a.docx", {"word/document.xml": '<w:t a="x>y">某某</w:t><w:t a="x>y">銀行</w:t>'})
        self.commit({})
        self.refused("private-term 1: a.docx!word/document.xml:1", FAST_PRIVATE_TERMS="某某銀行")

    def test_a_volume_beside_other_letters(self):
        volume = "/Vol" + "umes/disk/x"
        for number, before in enumerate(("-L", "-I", "file://localhost", "a\\n", "http://host.example/a\\n", "https://host.example ")):
            with self.subTest(before=before), self.undone():
                self.commit({f"{number}.txt": before + volume})
                self.refused(f"home-folder: {number}.txt:1")
        addresses = ("http://host.example", "https://host.example/api", "HTTPS://host.example:8080", "http://host.example/v1.")
        self.commit({"web.txt": "".join(f"see <{address}{volume}>\n" for address in addresses)})
        self.passes()

    def test_a_volume_right_after_a_web_address(self):
        volume = "/Vol" + "umes/disk/x"
        for number, between in enumerate((":", ",", ";", ")", "]", "|", "?at=", "/")):
            with self.subTest(between=between), self.undone():
                self.commit({f"{number}.txt": "https://host.example" + between + volume})
                self.refused(f"home-folder: {number}.txt:1")

    def test_a_folder_behind_an_option_or_this_machine(self):
        home, users, drive = "/ho" + "me/wang", "/Us" + "ers/wang", "/c/Us" + "ers/wang"
        forms = (f"-I{home}/include", f"cc -L{users}/lib", f'"-I{drive}"', f"flags=-L{home}", f"a,-I{home}",
                 f"`-I{home}`", f"file://localhost{home}/x", f"FILE://LOCALHOST{users}")
        for number, form in enumerate(forms):
            with self.subTest(number), self.undone():
                self.commit({f"{number}.txt": form})
                self.refused(f"home-folder: {number}.txt:1")
        fine = ("https://host.example/home/about", "http://localhost/home/about", "https://host.example/a-b/home/about",
                "see docs/x-y/home/about", "-I/home/user/include")
        self.commit({"fine.txt": "\n".join(fine)})
        self.passes()

    def test_what_follows_an_escaped_line_end(self):
        samples = {
            "secret": KEYS[0],
            "private-address": ADDRESS,
            "private-host": HOST,
            "home-folder": "/ho" + "me/wang",
            "email": PERSON,
            "private-term 1": "zorblax",
        }
        homes = {"mac": "/Us" + "ers/wang", "windows": "C:\\Us" + "ers\\wang", "bash": "/c/Us" + "ers/wang"}
        cases = [(rule, rule, sample) for rule, sample in samples.items()]
        cases += [(name, "home-folder", sample) for name, sample in homes.items()]
        # As a log kept as JSON writes them, once and twice.
        escapes = ("\\n", "\\t", "\\r", "\\\\n", "\\u0022")
        files = {}
        for number, (_, _, sample) in enumerate(cases):
            files |= {f"{number}-{at}.json": f"one\ntwo{escape}{sample} end\n" for at, escape in enumerate(escapes)}
        self.commit(files)
        code, said = self.run_check("tree", FAST_PRIVATE_TERMS="zorblax")
        self.assertEqual(code, 1, said)
        for number, (case, rule, _) in enumerate(cases):
            for at, escape in enumerate(escapes):
                with self.subTest(case, escape=escape):
                    # An address has its name before the @, which the letter of the escape only makes longer.
                    self.assertIn(f"public-check: {rule}: {number}-{at}.json:2\n", said)
                    self.assertEqual(said.count(f"{rule}: {number}-{at}.json:"), 1)

    def test_what_an_escape_does_not_make_private(self):
        lines = (
            "C:\\temp\\new\\report.txt",
            "C:\\Us" + "ers\\Public\\results",
            "C:\\\\Us" + "ers\\\\runneradmin\\\\temp",
            "https://host.example\\t/home/user\\n",
            "https:\\u002f\\u002fhost.example\\u002fVol" + "umes\\u002f12",
        )
        self.commit({"a.txt": "\n".join(lines) + "\n"})
        self.passes(FAST_PRIVATE_TERMS="zorblax")
        # An exception for a name after a backslash still holds, though the letter looks like an escape's.
        name = "thing." + "bank.inter" + "nal"
        allow = "private-host b.txt " + name.replace(".", "\\.") + "\n"
        self.commit({"b.txt": "share\\" + name + "\n", ".public-check-allow": allow})
        self.passes()

    def test_what_opens_first_holds_what_follows(self):
        name = '<w:comment w:author="王小明"/>'
        forms = {
            "comment": f"<a><!-- <![CDATA[ -->{name}<t><![CDATA[x]]></t></a>",
            "instruction": f"<a><?x <![CDATA[ ?>{name}<t><![CDATA[x]]></t></a>",
            "section": f"<a><![CDATA[<!--]]>{name}<!-- x --></a>",
            "no end": f"<a><!-- <![CDATA[ {name}</a>",
        }
        for number, form in enumerate(forms.values()):
            self.package(f"{number}.docx", {"word/comments.xml": form})
        self.commit({})
        said = self.refused("author: 0.docx")
        for number in range(len(forms)):
            self.assertIn(f"public-check: author: {number}.docx\n", said)
        self.back()
        # What a comment holds is still read, also a section that is written in it, and the lines stay.
        self.package("a.docx", {"word/document.xml": "<a>\n<!-- <![CDATA[Zorblax]]> -->\n</a>"})
        self.package("b.docx", {"word/document.xml": "<a><?x <![CDATA[ ?>\n<t>Zorb<![CDATA[lax]]></t></a>"})
        self.commit({})
        said = self.refused("private-term 1: a.docx!word/document.xml", FAST_PRIVATE_TERMS="Zorblax")
        self.assertIn("private-term 1: b.docx!word/document.xml", said)

    def test_core_properties_and_xml_under_other_endings(self):
        core = "<coreProperties><creator>王小明</creator></coreProperties>"
        self.package("a.docx", {"package/services/metadata/core-properties/1f.psmdcp": core})
        self.package("b.docx", {"word/other.data": '\ufeff \n<a><b w:author="王小明"/></a>'})
        self.package("c.docx", {"word/other": '<?xml version="1.0"?><a><author>王小明</author></a>'.encode("utf-16")})
        self.package("d.docx", {"word/other.data": '<a><w:t>Zorb</w:t><w:t>lax</w:t></a>'})
        self.commit({})
        said = self.refused("author: a.docx", FAST_PRIVATE_TERMS="Zorblax")
        for found in ("author: b.docx", "author: c.docx", "private-term 1: d.docx!word/other.data"):
            self.assertIn(f"public-check: {found}", said)

    def test_the_other_fields_that_name_people(self):
        fields = ["meta:printed-by", "meta:creator-initials", "text:author-name", "text:author-initials", "text:creator",
                  "text:initial-creator", "text:printed-by"]
        fields += [f"text:sender-{part}" for part in ("firstname", "lastname", "initials", "email", "company")]
        for number, field in enumerate(fields):
            self.package(f"{number}.odt", {"content.xml": f'<text:p><{field} text:fixed="true">王小明</{field}></text:p>'})
        self.package("shared.xlsx", {"xl/revisions/userNames.xml": '<users><userInfo guid="{1}" name="王小明" id="1"/></users>'})
        self.package("printed.ods", {"meta.xml": "<m:printed-by>王小明</m:printed-by>"})
        # A field without content names nobody, and what follows it is not its own.
        self.package("empty.odt", {"content.xml": '<text:p><text:creator text:fixed="false"/> said</text:p>'})
        self.package("words.docx", {"word/document.xml": "<a><sender-firstname>x</sender-firstname><creator>x</creator></a>"})
        self.commit({})
        said = self.refused("author: shared.xlsx")
        for number in range(len(fields)):
            self.assertIn(f"public-check: author: {number}.odt\n", said)
        self.assertIn("public-check: author: printed.ods\n", said)
        self.assertNotIn("empty.odt", said)
        self.assertNotIn("words.docx", said)

    def test_the_names_of_files_inside_office_files(self):
        self.package("a.docx", {"word/embeddings/key.pfx": "x", "b/.env": "x"})
        self.package("inner.xlsx", {"id_rsa": "x"})
        self.package("c.docx", {"word/embeddings/book.xlsx": (self.repo / "inner.xlsx").read_bytes()})
        (self.repo / "inner.xlsx").unlink()
        self.package("d.docx", {"Zorblax.pem.pfx": "x"})
        self.commit({})
        said = self.refused("file-name: a.docx!word/embeddings/key.pfx", FAST_PRIVATE_TERMS="Zorblax")
        for place in ("a.docx!b/.env", "c.docx!word/embeddings/book.xlsx!id_rsa", "d.docx!part 1"):
            self.assertIn(f"public-check: file-name: {place}\n", said)
        self.assertNotIn("Zorblax", said)
        self.back()
        allow = "file-name a.docx key\\.pfx\n"
        self.package("a.docx", {"key.pfx": "x"})
        self.commit({".public-check-allow": allow})
        self.passes()

    def test_the_other_name_of_a_file_inside_an_office_file(self):
        """The name in the extra field 0x7075 is the one that Python shows, the other stays in the file."""
        plain, other = "word/key.pfx", "word/a.bin"
        field = struct.pack("<BL", 1, zlib.crc32(plain.encode())) + other.encode()
        part = zipfile.ZipInfo(plain)
        part.extra = struct.pack("<HH", 0x7075, len(field)) + field
        with zipfile.ZipFile(self.repo / "a.docx", "w") as out:
            out.writestr(part, "x")
        self.commit({})
        self.refused("file-name: a.docx!")

    def test_a_part_that_is_larger_than_it_says(self):
        data = io.BytesIO()
        with zipfile.ZipFile(data, "w", zipfile.ZIP_DEFLATED) as out:
            out.writestr("word/a.xml", bytes(200 * 1024 * 1024))
        forged = bytearray(data.getvalue())
        # The size in the central directory, which is what is read.
        at = forged.index(b"PK\x01\x02") + 24
        forged[at : at + 4] = struct.pack("<L", 10)
        with mock.patch.dict(os.environ, self.environment(), clear=True):
            looked = check.Check(check.Git(str(self.repo)))
        tracemalloc.start()
        try:
            looked.file(bytes(forged), "a.docx", "a.docx")
            peak = tracemalloc.get_traced_memory()[1]
        finally:
            tracemalloc.stop()
        self.assertIn(("unreadable", "a.docx"), looked.found)
        self.assertLess(peak, 32 * 1024 * 1024)

    def test_other_ways_of_packing_are_not_read(self):
        with zipfile.ZipFile(self.repo / "a.docx", "w", zipfile.ZIP_BZIP2) as out:
            out.writestr("word/document.xml", "<a/>")
        self.commit({})
        self.refused("unreadable: a.docx")

    def test_what_looks_like_an_attribute_takes_no_longer(self):
        forms = (
            '<person a="1" ' * 40_000,
            "<person " + 'a="" ' * 100_000,
            "<person " + " name " * 100_000,
            '<author x="' * 40_000,
            "author='" * 50_000 + 'author="' * 50_000,
            "<a" + " " * 200_000 + "b" + " " * 200_000,
            "<" + '""' * 200_000,
            "<a " + "b" * 400_000 + ">",
            "<" + "a:" * 200_000 + ">",
            "<a>\n" * 100_000,
            "<!--<?<![CDATA[" * 100_000,
        )
        for number, form in enumerate(forms):
            self.package(f"{number}.docx", {"word/document.xml": form})
        self.package("properties.docx", {"docProps/core.xml": "<a:creator " * 40_000 + "<" + "a." * 200_000})
        self.commit({})
        start = time.monotonic()
        # Some of these do name an author, so only the time counts here.
        self.push()
        self.assertLess(time.monotonic() - start, 60)

    def test_names_inside_office_files_in_another_encoding(self):
        with zipfile.ZipFile(self.repo / "a.docx", "w") as out:
            # zipfile would write such a name as UTF-8, so the bytes are put in afterwards.
            out.writestr("x" * 8, "a")
        raw = (self.repo / "a.docx").read_bytes().replace(b"x" * 8, "某某銀行".encode("cp950"))
        self.commit({"a.docx": raw})
        self.refused("private-term 1: a name inside a.docx", FAST_PRIVATE_TERMS="某某銀行")

    def test_office_text_names_and_encodings(self):
        self.package("cdata.docx", {"word/document.xml": f"<w:t><![CDATA[{PERSON}]]></w:t>"})
        self.package("name.docx", {f"word/media/{PERSON}.bin": b"\x89\0\0"})
        # No mark, and a zero byte: the first way to read it is not the right one.
        self.package("wide.docx", {"word/document.xml": f"<w:t>{PERSON}</w:t>".encode("utf-16-le")})
        self.commit({})
        said = self.refused("email: cdata.docx")
        self.assertIn("email: a name inside name.docx", said)
        self.assertIn("email: wide.docx!word/document.xml", said)
        self.assertNotIn(PERSON, said)

    def test_sections_that_never_end_take_no_longer(self):
        self.package("a.docx", {"word/document.xml": "<![CDATA[" * 200_000})
        self.commit({})
        start = time.monotonic()
        self.passes()
        self.assertLess(time.monotonic() - start, 30)

    def test_a_second_name_of_a_part_inside_an_office_file(self):
        """A ZIP file may give a part another name in UTF-8, in the extra field 0x7075."""
        plain, other = "word/a.xml", "word/某某銀行.xml"
        field = struct.pack("<BL", 1, zlib.crc32(plain.encode())) + other.encode()
        part = zipfile.ZipInfo(plain)
        part.extra = struct.pack("<HH", 0x7075, len(field)) + field
        with zipfile.ZipFile(self.repo / "a.docx", "w") as out:
            out.writestr(part, f"<t>{PERSON}</t>")
        with zipfile.ZipFile(self.repo / "a.docx") as made:
            if made.namelist() == [plain]:
                self.skipTest("this Python does not read the extra field 0x7075, which came with 3.12")
        self.commit({})
        said = self.refused("private-term 1: a name inside a.docx", FAST_PRIVATE_TERMS="某某銀行")
        self.assertIn("email: a.docx!part 1:1", said)
        self.assertNotIn("某某銀行", said)

    def test_the_author_of_a_pdf(self):
        name = "王小明"
        forms = {
            "plain": b"/Author (Wang)",
            "hex": b"/Author <" + b"\xfe\xff".hex().encode() + name.encode("utf-16-be").hex().encode() + b">",
            "xmp": f"<dc:creator>\n<rdf:Seq><rdf:li>{name}</rdf:li></rdf:Seq></dc:creator>".encode(),
        }
        self.commit({f"{form}.pdf": b"%PDF-1.7\n" + text for form, text in forms.items()} | {"none.pdf": b"%PDF-1.7\n/Author ()"})
        said = self.refused("author: plain.pdf")
        self.assertIn("author: hex.pdf", said)
        self.assertIn("author: xmp.pdf", said)
        self.assertNotIn("author: none.pdf", said)

    def test_a_very_long_author_is_still_an_author(self):
        self.commit(
            {
                "a.pdf": b"%PDF-1.7\n/Author (" + b"w" * 5_000 + b")",
                "b.pdf": b"%PDF-1.7\n/Author <" + b"57" * 5_000 + b">",
                "c.pdf": b"%PDF-1.7\n<dc:creator><rdf:Seq><rdf:li>" + b"w" * 5_000 + b"</rdf:li>",
                "d.pdf": b'%PDF-1.7\n<dc:creator xml:lang="x"><rdf:Seq><rdf:li a="1">Wang</rdf:li></rdf:Seq></dc:creator>',
                "e.pdf": b"junk\n%PDF-1.7\n/Author (Wang)",
                "f.txt": f"A file begins with %PDF then. {PERSON}\n",
            }
        )
        said = self.refused("author: a.pdf")
        for name in "bcde":
            self.assertIn(f"public-check: author: {name}.pdf\n", said)
        # A text that only names the format is still read as text.
        self.assertIn("public-check: email: f.txt:1", said)

    def test_the_author_of_a_pdf_in_utf_8(self):
        text = "%PDF-1.7\n/Author (王小明)".encode()
        xmp = "%PDF-1.7\n<dc:creator><rdf:Seq><rdf:li>王小明</rdf:li>".encode()
        allow = "author a.pdf 王小明\nauthor b.pdf 王小明\n"
        self.commit({"a.pdf": text, "b.pdf": xmp, ".public-check-allow": allow})
        self.passes()
        self.commit({"c.pdf": b"%PDF-1.7\n/Author (Jos\xe9)", ".public-check-allow": allow + "author c.pdf José\n"})
        self.passes()

    def test_parentheses_in_the_author_of_a_pdf(self):
        forms = (b"((anonymous) Wang)", b"(anonymous (Wang))", b"(\\( (a (b)) Wang)", b"(anonymous (Wang", b"((anonymous", b"(unknown))")
        self.commit({f"{number}.pdf": b"%PDF-1.7\n/Author " + form for number, form in enumerate(forms)})
        said = self.refused("author: 0.pdf")
        for number in (1, 2, 3):
            self.assertIn(f"public-check: author: {number}.pdf\n", said)
        self.assertIn("public-check: author: 4.pdf\n", said)
        self.assertNotIn("5.pdf\n", said.replace("cannot be read: 5.pdf\n", ""))
        self.back()
        self.commit({"a.pdf": b"%PDF-1.7\n/Author ((anonymous))"})
        self.passes()

    def test_the_author_of_a_pdf_in_other_encodings(self):
        name = "王小明"
        forms = {
            "hex": b"/Author <" + (b"\xfe\xff" + name.encode("utf-16-be")).hex().encode() + b">",
            "wide": b"/Author (\xfe\xff" + name.encode("utf-16-be") + b")",
            "little": b"/Author (\xff\xfe" + name.encode("utf-16-le") + b")",
            "marked": b"/Author (\xef\xbb\xbf" + name.encode() + b")",
        }
        files = {f"{form}.pdf": b"%PDF-1.7\n" + text for form, text in forms.items()}
        self.commit(files)
        said = self.refused("author: hex.pdf")
        for form in forms:
            self.assertIn(f"public-check: author: {form}.pdf\n", said)
        # An exception holds only when the name is read as what it is.
        self.commit({".public-check-allow": "".join(f"author {file} {name}\n" for file in files)})
        self.back()
        self.commit(files | {".public-check-allow": "".join(f"author {file} {name}\n" for file in files)})
        self.passes()

    def test_what_looks_like_an_author_takes_no_longer(self):
        forms = (
            b"/Author(" * 100_000,
            b"/Author" + b" " * 400_000,
            b"<dc:creator><rdf:" + b"a" * 400_000,
            b"<dc:creator>" * 50_000,
            b"<dc:creator><rdf:a " * 50_000,
            (b"/Author(" + b"(" * 992) * 500,
        )
        self.commit({f"{number}.pdf": b"%PDF-1.7\n" + form for number, form in enumerate(forms)})
        start = time.monotonic()
        self.run_check("tree")
        self.assertLess(time.monotonic() - start, 30)

    def test_very_many_findings(self):
        self.commit({"a.txt": f"{PERSON}\n" * 100_000})
        start = time.monotonic()
        self.assertEqual(self.run_check("tree")[0], 1)
        self.assertLess(time.monotonic() - start, 30)

    def test_one_long_line_takes_no_longer_than_many(self):
        self.commit({name: text * 400_000 for name, text in (("a.txt", "a"), ("b.txt", "a."), ("c.xml", "<"), ("d.txt", "a@"))})
        start = time.monotonic()
        self.passes()
        self.assertLess(time.monotonic() - start, 30)

    def test_many_backslashes_take_no_longer(self):
        forms = ("\\" * 400_000, "\\n" * 200_000, ("\\" * 1_000 + "x") * 400, "\\u" * 200_000)
        self.commit({f"{number}.txt": form for number, form in enumerate(forms)})
        start = time.monotonic()
        self.passes(FAST_PRIVATE_TERMS="zorblax")
        self.assertLess(time.monotonic() - start, 30)

    def test_a_picture_is_named_for_a_person_to_look_at(self):
        self.commit({"a.png": b"\x89PNG\r\n\x1a\n\0\0\0"})
        self.assertIn("look at it yourself", self.passes())


# Samples for the rules, put together only when the tests run.
ADDRESS = "192." + "168.3.7"
HOST = "files01." + "bank.cor" + "p"
HOMES = ("/ho" + "me/", "/Us" + "ers/", "/c/Us" + "ers/", "/mnt/c/Us" + "ers/", "C:\\Us" + "ers\\", "C:/Us" + "ers/")
KEYS = (
    SAMPLE,
    "_".join(("github", "pat", MADE_UP * 15)),
    "-".join(("glpat", MADE_UP * 5)),
    "AKIA" + "A1B2" * 4,
    "ASIA" + "A1B2" * 4,
    "AIza" + "x" * 35,
    "-".join(("sk", "ant", MADE_UP * 5)),
    "-".join(("xoxb", MADE_UP * 3)),
    "_".join(("npm", MADE_UP * 9)),
    "-".join(("pypi", MADE_UP * 13)),
)


class Boundaries(unittest.TestCase):
    """What stands beside a thing: Chinese and its punctuation are not parts of a word here."""

    BEFORE = ("", " ", "中", "，", "。", "：", "（")
    AFTER = ("", " ", "中", "，", "。", "）", ".", ". ")

    def found(self, rule, sample, before=None, after=None):
        for left in self.BEFORE if before is None else before:
            for right in self.AFTER if after is None else after:
                with self.subTest(rule, sample=sample, left=left, right=right):
                    self.assertTrue(check.RULES[rule].search(left + sample + right))

    def not_found(self, rule, *texts):
        for text in texts:
            with self.subTest(rule, text=text):
                self.assertIsNone(check.RULES[rule].search(text))

    def test_keys(self):
        for key in KEYS:
            self.found("secret", key, before=(*self.BEFORE, ".", "_"), after=(*self.AFTER, "_"))
            self.not_found("secret", "a" + key, "7" + key)
        for key in ("AKIA" + "A1B2" * 4, "_".join(("npm", MADE_UP * 9))):
            self.not_found("secret", key + "a", key + "7")

    def test_mail_addresses(self):
        for left in (*self.BEFORE, ".", "_"):
            for right in (*self.AFTER, "_"):
                with self.subTest(left=left, right=right):
                    match = check.EMAIL.search(left + PERSON + right)
                    self.assertTrue(match)
                    self.assertEqual(match[1], PERSON.split("@")[1])

    def test_private_addresses(self):
        self.found("private-address", ADDRESS, before=(*self.BEFORE, ".", "_", "a."), after=(*self.AFTER, "_"))
        self.not_found("private-address", "1." + ADDRESS, "1" + ADDRESS, ADDRESS + ".4",
                       "1.10." + "1.2.3", "10." + "1.2.3.4")

    def test_private_hosts(self):
        self.found("private-host", HOST, before=(*self.BEFORE, " .", "中."))
        self.found("private-host", "bank.inter" + "nal")
        inner = "x.inter" + "nal"
        self.not_found("private-host", inner + "(", inner + ".Foo", inner + "._x", inner + "_", inner + "-a", inner + "a",
                       "a_" + inner, "中-" + inner, "a_." + inner, "files.example.inter" + "nal", "中.example.inter" + "nal")

    def test_home_folders(self):
        for folder in HOMES:
            for name in ("wang", "王小明", "Émile", "7wang"):
                self.found("home-folder", folder + name)
        for folder in HOMES[:4]:
            self.not_found("home-folder", "a" + folder + "wang", "_" + folder + "wang", "." + folder + "wang")
        for folder in HOMES[4:]:
            self.found("home-folder", folder + "wang", before=(".", "_"))
        # With forward slashes the rest is a folder of its own, after the colon.
        self.not_found("home-folder", "a" + HOMES[4] + "wang")
        for folder in HOMES:
            for right in ("", " ", "，", "。", "/notes", "."):
                self.not_found("home-folder", folder + "user" + right)
            # A name that only begins like one that is fine.
            self.found("home-folder", folder + "user王小明")

    def test_a_name_that_goes_on_is_not_one_that_is_fine(self):
        for folder in HOMES:
            for name in ("user-abc", "me.abc", "user.王"):
                self.found("home-folder", folder + name)
            for rest in ("user.", "user. ", "user/notes", "user-", "me.。"):
                self.not_found("home-folder", folder + rest)

    def test_project_links_in_any_case(self):
        for host in ("claude" + ".ai", "Claude" + ".AI"):
            self.found("project-link", host + "/code/project/abc")
            self.found("project-link", host.upper() + "/SHARE/abc")
            self.not_found("project-link", host + "/docs/abc")

    def test_a_drive_with_a_chinese_name(self):
        self.found("home-folder", "/Vol" + "umes/備份碟")
        self.found("home-folder", "/Vol" + "umes/Backup")
        self.found("home-folder", "file:///Vol" + "umes/Backup")

    def test_the_volumes_of_a_web_address(self):
        for before in ("https://host.example", "https://host.example/api", "http://localhost:8080", "/v1.", "my-", "a_"):
            self.not_found("home-folder", before + "/vol" + "umes/12")
        # The whole name is found, as an exception has to cover it.
        found = check.RULES["home-folder"].search("see /Vol" + "umes/Backup-2.old/x")
        self.assertEqual(found[0], "/Vol" + "umes/Backup-2.old")


def looked_at(terms=(), allow=""):
    """A check without a repository."""
    with mock.patch.object(check, "read_terms", return_value=list(terms)):
        looked = check.Check(None)
    looked.allowed = check.Allowed(allow)
    return looked


class Hidden(unittest.TestCase):
    """What stands right behind a colour code or a percent sign, or is written with them."""

    FOLDER = HOMES[0] + "wang"

    def text(self, text, allow="", terms=(), binary=False):
        looked = looked_at(terms, allow)
        looked.text(text, "a.txt", "a.txt", binary)
        return set(looked.found)

    def test_behind_a_colour_code_or_a_percent_sign(self):
        escape = "\x1b"
        colours = [escape + "[31m", *("\\" + written + "[0;1m" for written in ("x1b", "u001b", "033", "e"))]
        for before in (*colours, "a%3D", "a%2F", "a%E4%B8%AD"):
            for rule, thing in (("secret", SAMPLE), ("home-folder", self.FOLDER), ("private-term 1", "zorblax")):
                with self.subTest(rule, before=before):
                    self.assertEqual(self.text(f"x\n{before}{thing}", terms=["zorblax"]), {(rule, "a.txt:2")})

    def test_written_with_percent_signs(self):
        folder = self.FOLDER.replace("/", "%2F")
        self.assertEqual(self.text(f"a%0A%0D\n{folder}"), {("home-folder", "a.txt:2")})
        self.assertEqual(self.text("to=" + PERSON.replace("@", "%40")), {("email", "a.txt:1")})
        # Bytes that are no UTF-8 stay as they are, also beside some that are.
        self.assertEqual(self.text(f"%DA%E4%B8 {folder}"), {("home-folder", "a.txt:1")})

    def test_a_web_address_keeps_its_path(self):
        page = (HOMES[0] + "about").replace("/", "%2F")
        for address in (f"https://a.test/{page}", f"https://a.test/x%20y/{page}", f"<a href=\"http://a.test/b{page}\">"):
            with self.subTest(address):
                self.assertEqual(self.text(address), set())
        # What it asks for is read like any text, as it is when written plainly.
        self.assertEqual(self.text(f"https://a.test/?at={page}"), {("home-folder", "a.txt:1")})
        self.assertEqual(self.text(f"https://a.test/a%20{SAMPLE}"), {("secret", "a.txt:1")})

    def test_a_binary_file_is_taken_as_it_is(self):
        self.assertEqual(self.text("a%3D" + SAMPLE, binary=True), set())

    def test_an_exception_holds_only_at_its_place(self):
        allow = f"email a.txt n{check.re.escape(PERSON)}\n"
        written = "\\n" + PERSON
        self.assertEqual(self.text(written, allow), set())
        elsewhere = PERSON.replace("@", "&#64;")
        self.assertEqual(self.text(f"{written}\n{elsewhere}", allow), {("email", "a.txt:2")})
        # Written the same way elsewhere it is the same thing, and reviewed by the same line.
        self.assertEqual(self.text(f"{written}\n{written}", allow), set())
        self.assertEqual(self.text("%20" + PERSON, f"email a.txt %20{check.re.escape(PERSON)}\n"), set())

    def test_very_many_exceptions_take_no_longer(self):
        start = time.monotonic()
        host = PERSON.partition("@")[2]
        text = "".join(f"\\nu{number}@{host}\n" for number in range(80_000))
        self.assertEqual(self.text(text, f"email a.txt nu[0-9]+@{check.re.escape(host)}\n"), set())
        self.assertLess(time.monotonic() - start, 10)

    def test_many_percent_signs_and_colour_codes_take_no_longer(self):
        start = time.monotonic()
        for form in ("%" * 400_000, "%E4" * 100_000, "\\" * 400_000 + "e", "\x1b[" * 100_000, "https://a.test/%41" * 20_000):
            self.text(form, terms=["zorblax"])
        self.assertLess(time.monotonic() - start, 30)

    def test_more_ways_to_write_a_home_folder(self):
        users, home = "Us" + "ers", "ho" + "me"
        forms = [f"-isystem{self.FOLDER}", f"(-I{self.FOLDER}", f"-IC:\\{users}\\wang", f"-isystemC:/{users}/wang"]
        for slash in ("\\/", "\\\\\\/"):
            forms += [slash.join(("", folder, "wang")) for folder in (home, users)]
            forms += [slash.join(("", "mnt", "c", users, "wang")), "C:" + slash.join(("", users, "wang"))]
        forms.append("C:" + ("\\" * 4).join(("", users, "wang")))
        for option in ("-iquote", "-idirafter", ";-I", ";-isystem", "x;-iquote"):
            forms += [option + self.FOLDER, f"{option}C:/{users}/wang"]
        for count in (5, 8):
            slashes = "\\" * count
            forms += ["C:" + slashes.join(("", users, "wang")), f"{slashes}/{home}{slashes}/wang"]
            forms.append(f"C:{slashes}/{users}{slashes}/wang")
        for form in forms:
            with self.subTest(form):
                self.assertEqual(self.text(f'"{form}"'), {("home-folder", "a.txt:1")})
        for fine in (f"https:\\/\\/a.test\\/{home}\\/about", f"a\\/{home}\\/about", f"\\/{home}\\/user\\/x"):
            with self.subTest(fine):
                self.assertEqual(self.text(f'"{fine}"'), set())

    def test_digits_alone_are_not_found_beside_letters(self):
        self.assertEqual(self.text("ab123456cd 9f123456 123456e", terms=["123456"]), set())
        for text in ("no. 123456.", "(123456)", "id_123456", "編號123456號"):
            with self.subTest(text):
                self.assertEqual(self.text(text, terms=["123456"]), {("private-term 1", "a.txt:1")})


    def test_a_backslash_written_another_way(self):
        written = ("&#92;", "&#x5c;", "&#x5C;", "\\u005c", "\\u{5c}", "\\U0000005c", "%5C", "%5c")
        for slash in (*written, "&#92;&#92;", "\\&#92;", "%5C\\", "&#92;\\u005c"):
            for letter in "ntr":
                for rule, thing in (("secret", SAMPLE), ("home-folder", self.FOLDER), ("private-term 1", "zorblax")):
                    with self.subTest(rule, slash=slash, letter=letter):
                        self.assertEqual(self.text(f"x\nx{slash}{letter}{thing}", terms=["zorblax"]), {(rule, "a.txt:2")})

    def test_a_drive_right_after_a_written_line_end(self):
        users = "Us" + "ers"
        for letter in "ntr":
            for name in ("nancy", "tom", "rob"):
                for before in ("\\", "\\\\", "&#92;", "%5C"):
                    for between in ("\\", "\\\\", "/"):
                        text = f'"a{before}{letter}C:{between}{users}{between}{name}"'
                        with self.subTest(text):
                            self.assertEqual(self.text(text), {("home-folder", "a.txt:1")})
        for option in ("-I", "-isystem", "-iquote"):
            text = f'"a\\n{option}C:\\\\{users}\\\\nancy"'
            with self.subTest(text):
                self.assertEqual(self.text(text), {("home-folder", "a.txt:1")})
        for fine in ("x", "n", "\\x", "\\."  + "n"):
            with self.subTest(fine):
                self.assertEqual(self.text(f"{fine}C:\\{users}\\wang"), set())

    def test_every_control_code_of_a_terminal(self):
        escape, bell = "\x1b", "\x07"
        codes = [escape + code for code in ("[K", "[?25h", "[1G", "[>4;2m", "[2 q", "[!p", "[200~", "(B", "]0;title" + bell)]
        codes.append(f"{escape}]8;;https://a.test/{escape}\\")
        codes.append(f"{escape}(B{escape}[m")
        for written in ("\\x1b", "\\x1B", "\\u001B", "\\\\033", "\\e"):
            codes += [written + "[31m", written + "[?25l", f"{written}]0;title\\a", f"{written}]8;;u{written}\\\\"]
        for code in codes:
            for rule, thing in (("secret", SAMPLE), ("home-folder", self.FOLDER), ("private-term 1", "zorblax")):
                with self.subTest(rule, code=code):
                    # Joined to the letter before it, only a space in place of the code finds the thing.
                    self.assertEqual(self.text(f"x{code}{thing}", terms=["zorblax"]), {(rule, "a.txt:1")})
        # What ends a code and a backslash behind it: the code that the backslash begins is read.
        self.assertEqual(self.text(f"{escape}]8;;u{escape}\\\\e[m{self.FOLDER}"), {("home-folder", "a.txt:1")})

    def test_a_control_code_in_the_middle_of_a_thing(self):
        # As `grep --color` marks what it found.
        marks = ("\x1b[01;31m\x1b[K", "\x1b[m\x1b[K", "\\x1b[0m", "\\e[1;32m")
        things = (("secret", SAMPLE), ("home-folder", self.FOLDER), ("private-term 1", "zorblax"), ("email", PERSON))
        for mark in marks:
            for rule, thing in things:
                for at in (1, 4, len(thing) - 1):
                    with self.subTest(rule, mark=mark, at=at):
                        text = f"a\n {thing[:at]}{mark}{thing[at:]}"
                        self.assertIn((rule, "a.txt:2"), self.text(f"x\n{text[3:]}", terms=["zorblax"]))
            with self.subTest("after the folder", mark=mark):
                self.assertEqual(self.text(f"{HOMES[0]}{mark}wang"), {("home-folder", "a.txt:1")})
        # Also behind a written line end, and written with percent signs.
        self.assertEqual(self.text(f"a\\n{SAMPLE[:5]}\\e[m{SAMPLE[5:]}"), {("secret", "a.txt:1")})
        self.assertEqual(self.text(f"{self.FOLDER[:3]}\x1b[m{self.FOLDER[3:]}".replace("/", "%2F")), {("home-folder", "a.txt:1")})

    def test_what_only_looks_like_a_control_code_is_read_as_well(self):
        # The one letter before the @ could end a code.
        rest = PERSON.partition("@")[2]
        for sign in ("%40", "\\u0040", "&#64;"):
            for code in ("\x1b[", "\\e["):
                with self.subTest(sign, code=code):
                    self.assertEqual(self.text(f"{code}a{sign}{rest}"), {("email", "a.txt:1")})
        self.assertEqual(self.text(f"\x1b[%2F{self.FOLDER[1:]}"), {("home-folder", "a.txt:1")})

    def test_percent_signs_in_small_letters(self):
        for before in ("a%3d", "a%2f", "a%e4%b8%ad", "a%c3%a9", "a%f0%9f%98%80"):
            with self.subTest(before):
                self.assertEqual(self.text(before + SAMPLE), {("secret", "a.txt:1")})

    def test_a_web_address_ends_at_an_escape(self):
        folder = self.FOLDER.replace("/", "%2F")
        self.assertEqual(self.text(f"https://a.test/x\x1b[0m{folder}"), {("home-folder", "a.txt:1")})

    def test_only_percent_signs_belong_to_a_web_address(self):
        page = HOMES[0] + "about"
        for written in ("&#47;", "&#x2F;"):
            for address in (f"https://a.test/{page}", f"https://a.test/a%20b/{page}"):
                with self.subTest(written, address=address):
                    text = address[:-len(page)] + page.replace("/", written)
                    self.assertEqual(self.text(text), {("home-folder", "a.txt:1")})
        self.assertEqual(self.text(f"http://a.test/{HOMES[0]}user\\u0041"), {("home-folder", "a.txt:1")})

    def test_the_way_that_keeps_written_line_ends(self):
        # The name begins with the letter of a line end, and is seen only when that is not taken out.
        users = "Us" + "ers"
        self.assertEqual(self.text(f"C:\\{users}%5C\\nancy"), {("home-folder", "a.txt:1")})

    def test_a_written_code_leaves_the_slashes_before_it(self):
        users, escape = "Us" + "ers", "\\u001b"
        slashes = "\\\\"
        for code in ("[31m", "[1m", "[1G", "[?25h"):
            with self.subTest(code):
                folder = f"C:{slashes}{users}{slashes}{escape}{code}wang"
                self.assertEqual(self.text(f'"{escape}{code}{folder}"'), {("home-folder", "a.txt:1")})

    def test_one_web_address_with_very_many_paths_takes_no_longer(self):
        text = "https://a.test/" + ("%20" + HOMES[1] + "wang") * 20_000
        start = time.monotonic()
        self.assertEqual(self.text(text), set())
        self.assertLess(time.monotonic() - start, 10)

    def test_line_ends_are_taken_out_of_every_way_of_reading(self):
        # Without the control codes: the one letter of the term would end a code.
        self.assertEqual(self.text("\x1b[a&#92;nzorblax", terms=["a zorblax"]), {("private-term 1", "a.txt:1")})
        # With the control codes deleted: a code stands inside the key.
        self.assertEqual(self.text(f"x&#92;n{SAMPLE[:2]}\x1b[m{SAMPLE[2:]}"), {("secret", "a.txt:1")})

    def test_percent_signs_are_also_left_as_they_are(self):
        domain = PERSON.partition("@")[2]
        self.assertEqual(self.text(f"\x1b[a%20&#64;{domain}"), {("email", "a.txt:1")})

    def test_only_an_address_with_percent_signs_is_passed_over(self):
        # The address ends at the code, and the folder that begins in it has no percent sign.
        folder = f"{HOMES[0][:3]}\x1b[m{HOMES[0][3:]}wang"
        self.assertEqual(self.text(f"https://a.test/{folder}"), {("home-folder", "a.txt:1")})

    def test_an_escape_as_tools_write_it(self):
        # bash, `cat -v`, `encodeURI`, Rust, XML twice, pytest and printf.
        escapes = ("\\E[31m", "^[[31m", "%1B[31m", "%1b%5B31m", "\\u{1b}[31m", "&#x1B;[31m", "&#27;[31m", "#x1B[31m")
        escapes += ("\\33[31m",)
        for code in escapes:
            for rule, thing in (("secret", SAMPLE), ("home-folder", self.FOLDER), ("private-term 1", "zorblax")):
                for before, line in (("", 1), ("\x1b[0m\n", 2)):
                    with self.subTest(rule, code=code, before=before):
                        found = self.text(f"{before}x{code}{thing}", terms=["zorblax"])
                        self.assertEqual(found, {(rule, f"a.txt:{line}")})
            with self.subTest("inside", code=code):
                self.assertIn(("secret", "a.txt:1"), self.text(f"{SAMPLE[:5]}{code}{SAMPLE[5:]}"))
            with self.subTest("behind a written line end", code=code):
                self.assertEqual(self.text(f"a\\n{code}{SAMPLE[:5]}{code}{SAMPLE[5:]}"), {("secret", "a.txt:1")})

    def test_the_codes_that_take_one_backslash_differ(self):
        self.assertNotEqual(check.LAST_CODE, check.CODE)
        self.assertNotEqual(check.OTHER_LAST_CODE, check.OTHER_CODE)
        self.assertNotEqual(check.TITLE_LAST_CODE, check.TITLE_CODE)

    def test_what_looks_like_an_escape_of_another_tool_is_read_as_well(self):
        # The first letter would end a code that `^[[` begins, and a real code stands inside the thing.
        for rule, thing in (("secret", SAMPLE), ("home-folder", self.FOLDER), ("private-term 1", "zorblax")):
            with self.subTest(rule):
                text = f"^[[{thing[:3]}\x1b[31m{thing[3:]}"
                self.assertEqual(self.text(text, terms=["zorblax"]), {(rule, "a.txt:1")})

    def test_the_edges_of_what_belongs_to_a_web_address(self):
        page = (HOMES[0] + "wang").replace("/", "%2F")
        # An escape that ends where the address begins is not a part of it.
        self.assertEqual(self.text(f"\\u0041https://a.test/{page}"), set())
        # One that ends where the folder ends is.
        self.assertEqual(self.text(f"https://a.test/{page[:-1]}&#103;"), {("home-folder", "a.txt:1")})
        # A percent sign right behind the folder is not a part of what was found.
        folder = f"{HOMES[0][:3]}\x1b[m{HOMES[0][3:]}wang"
        self.assertEqual(self.text(f"https://a.test/{folder}%20"), {("home-folder", "a.txt:1")})

    def test_very_many_escapes_of_every_kind_take_no_longer(self):
        start = time.monotonic()
        for form in ("^[", "^[[", "^[]", "#x1B]", "%1B", "%1B%5B", "%1B%5D", "&#27;]", "\\E]"):
            self.text(form * (400_000 // len(form)), terms=["zorblax"])
        self.assertLess(time.monotonic() - start, 30)

    def test_the_end_of_a_title_or_link_in_the_middle_of_a_thing(self):
        things = (("secret", SAMPLE, 5), ("private-term 1", "ACME", 2))
        for escape in ("\\u{1b}", "\\u{01b}", "\\u{00001B}"):
            # As Rust writes a string: the backslash of `ESC \` twice.
            for rule, thing, at in things:
                with self.subTest(rule, escape=escape):
                    text = f"{thing[:at]}{escape}]0;t{escape}\\\\{thing[at:]}"
                    self.assertEqual(self.text(text, terms=["ACME"]), {(rule, "a.txt:1")})
        # As `cat -v` shows it, with the backslash then doubled, as JSON does.
        self.assertEqual(self.text("AC^[]0;t^[\\\\ME", terms=["ACME"]), {("private-term 1", "a.txt:1")})
        # What follows it reads as another end once it is restored.
        text = "AC\\u{1b}]0;t\\u{1b}\\\\u0007cd"
        self.assertEqual(self.text(text, terms=["ACu0007cd"]), {("private-term 1", "a.txt:1")})
        # What follows `ESC \` begins like another end of a title.
        for rest in ("abcd", "x07cd", "u0007cd", "007cd"):
            for escape in ("^[", "#x1B"):
                with self.subTest(rest, escape=escape):
                    text = f"AC{escape}]0;t{escape}\\{rest}"
                    self.assertEqual(self.text(text, terms=["AC" + rest]), {("private-term 1", "a.txt:1")})

    def test_a_title_that_ends_in_a_bell_written_in_braces(self):
        # The escape written one way and the bell as Rust writes it.
        for name in ("x1b", "x1B", "u001b", "033", "33", "e", "E"):
            for bell in ("\\u{7}", "\\u{07}"):
                for rule, thing, at in (("secret", SAMPLE, 5), ("private-term 1", "ACME", 2)):
                    with self.subTest(rule, escape=name, bell=bell):
                        text = f"{thing[:at]}\\{name}]0;t{bell}{thing[at:]}"
                        self.assertEqual(self.text(text, terms=["ACME"]), {(rule, "a.txt:1")})

    def test_the_one_backslash_behind_a_written_escape(self):
        written = ("x1b", "x1B", "u001b", "u{1b}", "033", "33", "e", "E")
        for escape in ("\\" + name for name in written):
            for body in ("0;t", "8;;https://a.test/"):
                with self.subTest(escape, body=body):
                    text = f"{SAMPLE[:5]}{escape}]{body}{escape}\\{SAMPLE[5:]}"
                    self.assertEqual(self.text(text), {("secret", "a.txt:1")})

    def test_a_code_right_behind_a_title_that_ends_in_one_backslash(self):
        # What ends the title and the backslash of the next code read as the two backslashes of one end.
        for escape in ("\\x1b", "\\e", "\\033"):
            with self.subTest(escape):
                text = f"{escape}]0;t{escape}\\{escape}[m{self.FOLDER}"
                self.assertEqual(self.text(text), {("home-folder", "a.txt:1")})

    def test_a_web_address_ends_at_a_control_code_written_with_percent_signs(self):
        folder = self.FOLDER
        for code in ("%07", "%1B%5C", "%1b%5c"):
            with self.subTest(code):
                text = f"%1B%5D8;;https://a.test/{code}{folder}"
                self.assertEqual(self.text(text), {("home-folder", "a.txt:1")})

    def test_every_escape_right_behind_a_web_address(self):
        written = ("x1b", "x1B", "u001b", "u{1b}", "033", "33", "e", "E")
        escapes = ["\x1b", "^[", "%1B", "%1b", "&#27;", "&#x1B;", "#x1B", *("\\" + name for name in written)]
        for escape in escapes:
            with self.subTest(escape):
                text = f"https://a.test/a%20b{escape}[m{self.FOLDER}"
                self.assertEqual(self.text(text), {("home-folder", "a.txt:1")})
        # Either sign alone is a part of the address.
        page = self.FOLDER.replace("/", "%2F")
        self.assertEqual(self.text(f"https://a.test/a^b[1]/{page}"), set())

    def test_very_many_replacements_take_little_memory(self):
        text = "%41" * 200_000
        tracemalloc.start()
        try:
            form, where = check.unhidden(text, check.USUAL.hidden)
            peak = tracemalloc.get_traced_memory()[1]
        finally:
            tracemalloc.stop()
        self.assertEqual((len(form), where(199_999)), (200_000, (599_997, 600_000)))
        self.assertLess(peak, 15_000_000)


class Files(unittest.TestCase):
    """Authors, exceptions and what a person has to look at."""

    def file(self, content, path="a.pdf", allow=""):
        looked = looked_at(allow=allow)
        looked.file(content if isinstance(content, bytes) else content.encode(), path, path)
        return looked

    def package(self, parts, allow=""):
        data = io.BytesIO()
        with zipfile.ZipFile(data, "w") as out:
            for part, text in parts.items():
                out.writestr(part, text)
        return set(self.file(data.getvalue(), "a.docx", allow).found)

    def test_an_author_beside_a_comment(self):
        for text in (
            "<!-- <dc:creator><![CDATA[Wang]]></dc:creator> -->",
            "<dc:creator><!--x-->Wang</dc:creator>",
            "<dc:creator><?x?>Wang</dc:creator>",
            "<Company> <!--x--> <![CDATA[Wang]]></Company>",
        ):
            with self.subTest(text):
                self.assertEqual(self.package({"docProps/core.xml": text}), {("author", "a.docx")})

    def test_the_people_of_views_and_of_visio(self):
        for part, text in (
            ("xl/workbook.xml", '<customWorkbookView name="王小明" guid="{1}"/>'),
            ("visio/comments.xml", '<AuthorEntry ID="1" Name="王小明"/>'),
        ):
            with self.subTest(part):
                self.assertEqual(self.package({part: text}), {("author", "a.docx")})

    def test_the_printed_place_of_an_author_can_be_allowed(self):
        parts = {"word/a.bin": "<dc:creator>Wang</dc:creator>"}
        self.assertEqual(self.package(parts), {("author", "a.docx!word/a.bin")})
        self.assertEqual(self.package(parts, "author a.docx!word/a.bin Wang"), set())

    def test_every_creator_that_xmp_lists(self):
        listed = "%PDF-1.7\n<dc:creator><rdf:Seq><rdf:li>unknown</rdf:li><rdf:li>王小明</rdf:li></rdf:Seq></dc:creator>"
        self.assertEqual(set(self.file(listed).found), {("author", "a.pdf")})
        allowed = listed.replace("unknown", "Wang")
        self.assertEqual(set(self.file(allowed, allow="author a.pdf Wang").found), {("author", "a.pdf")})
        self.assertEqual(set(self.file(allowed, allow="author a.pdf Wang|王小明").found), set())
        # Other lists are not of creators.
        other = "%PDF-1.7\n<dc:creator/><dc:subject><rdf:Bag><rdf:li>words</rdf:li></rdf:Bag></dc:subject>"
        other += "<dc:creator></dc:creator><rdf:li>words</rdf:li>"
        self.assertEqual(set(self.file(other).found), set())

    def test_a_tool_in_escaped_parentheses(self):
        self.assertEqual(set(self.file("%PDF-1.7\n/Author (\\(anonymous\\))").found), set())
        self.assertEqual(set(self.file("%PDF-1.7\n/Author (\\(Wang\\))").found), {("author", "a.pdf")})

    def test_what_only_begins_like_a_pdf(self):
        folder = HOMES[0] + "wang"
        for start in ("%PDF", "%PDF-", "%PDF -1.7", "%PDFs are files"):
            with self.subTest(start):
                looked = self.file(f"{start}\n{PERSON}\n{folder.replace('/', '%2F')}\n/Author (Wang)\n", "a.txt")
                found = {("email", "a.txt:2"), ("home-folder", "a.txt:3"), ("author", "a.txt")}
                self.assertEqual((set(looked.found), looked.unseen), (found, ["a.txt"]))

    def test_a_text_about_pdf_is_none(self):
        looked = self.file("A file begins with %PDF and a version.\n/Author (Wang)\n", "a.txt")
        self.assertEqual((set(looked.found), looked.unseen), (set(), []))

    def test_a_small_picture_is_to_be_looked_at(self):
        for content in (b"\x89PNG\r\n\x1a\nabc", b"GIF89a-small", b"\xff\xd8\xff\xe0ab", b"PK\x05\x06 packed"):
            with self.subTest(content=content):
                self.assertEqual(self.file(content, "a.bin").unseen, ["a.bin"])
        chance = codecs.BOM_UTF16_LE + b"\x01\x00\x00\x00" * 8
        self.assertEqual(self.file(chance, "a.bin").unseen, ["a.bin"])
        for text in (codecs.BOM_UTF16_LE + "text\r\n".encode("utf-16-le"), b"BM is a text.\n"):
            self.assertEqual(self.file(text, "a.txt").unseen, [])

    def test_exceptions_with_a_mark_or_a_broken_expression(self):
        self.assertTrue(check.Allowed("\ufeffemail a.txt x\n")("email", "a.txt", "x"))
        # A broken expression, one that asks for too much and one that is nested too deeply.
        for broken in ("(", "x{99999999999}", "(" * 100_000 + ")" * 100_000):
            with self.subTest(broken[:20]), self.assertRaisesRegex(SystemExit, "line 2 is not understood"):
                check.Allowed(f"# x\nemail a.txt {broken}\n")


class Output(Repository):
    """A file name that is found is not printed anywhere."""

    TERM = "王小明"

    def package(self, name, parts):
        with zipfile.ZipFile(self.repo / name, "w", zipfile.ZIP_DEFLATED) as out:
            for part, text in parts.items():
                out.writestr(part, text)

    def names(self):
        term = self.TERM
        self.commit({f"{term}.png": b"\x89PNG\0 picture", f"{term}.pfx": "forbidden", f"{term}.docx": "no zip",
                     f"{term}/a.txt": SAMPLE, f"{term}.pdf": b"%PDF-1.7\n/Author (Wang)"})
        self.package(f"{term}.xlsx", {"docProps/core.xml": "<dc:creator>Wang</dc:creator>", "xl/a.xml": f"<t>{PERSON}</t>",
                                      "xl/b.bin": SAMPLE, f"{term}.docx": "no zip"})
        self.commit({})

        def blob(name):
            return "the file of object " + self.git("rev-parse", f"HEAD:{name}").stdout.decode()[:12]

        return blob

    def hidden(self, said, blob):
        term = self.TERM
        self.assertNotIn(term, said.replace(str(self.place), ""))
        for line in (
            f"cannot be read: {blob(term + '.png')}",
            f"file-name: {blob(term + '.pfx')}",
            f"unreadable: {blob(term + '.docx')}",
            f"secret: {blob(term + '/a.txt')}:1",
            f"author: {blob(term + '.pdf')}",
            f"author: {blob(term + '.xlsx')}",
            f"email: {blob(term + '.xlsx')}!xl/a.xml:1",
            f"secret: {blob(term + '.xlsx')}!xl/b.bin:1",
            f"a name inside {blob(term + '.xlsx')}",
            # What lies under a name that is hidden is still read as the kind of file it is.
            f"unreadable: {blob(term + '.xlsx')}!part 4",
        ):
            self.assertIn(line, said)

    def test_in_a_push(self):
        blob = self.names()
        self.hidden(self.refused("private-term 1", FAST_PRIVATE_TERMS=self.TERM), blob)

    def test_in_a_tree(self):
        blob = self.names()
        code, said = self.run_check("tree", FAST_PRIVATE_TERMS=self.TERM)
        self.assertEqual(code, 1, said)
        self.hidden(said, blob)

    def test_exceptions_go_by_the_real_path(self):
        name = f"{self.TERM}.txt"
        self.commit({name: SAMPLE, ".public-check-allow": f"secret {name} .*\n"})
        code, said = self.run_check("tree", FAST_PRIVATE_TERMS=self.TERM)
        self.assertEqual(code, 1, said)
        self.assertNotIn("secret:", said)

    def test_no_name_forges_a_line(self):
        name = "中文\nforged\r\x1b\u2028\u202e.png"
        self.commit({name: b"\x89PNG\0"})
        said = self.passes()
        self.assertIn("中文\\nforged\\r\\x1b\\u2028\\u202e.png", said)
        for character in "\x1b\u2028\u202e":
            self.assertNotIn(character, said)
        self.assertNotIn("\nforged", said)

    def test_a_name_that_git_cuts_shows_no_part_of_itself(self):
        self.commit({f"wang\n{self.TERM}.png": b"\x89PNG\0"})
        said = self.refused("private-term 1: a file name in", FAST_PRIVATE_TERMS=self.TERM)
        self.assertNotIn("wang", said.replace(str(self.place), ""))


class Objects(Repository):
    def test_a_replacement_hides_nothing(self):
        self.commit({"a.txt": SAMPLE})
        secret = self.git("rev-parse", "HEAD:a.txt").stdout.decode().strip()
        clean = self.git("rev-parse", "HEAD:README.md").stdout.decode().strip()
        self.git("replace", secret, clean)
        self.refused("secret: a.txt:1")
        code, said = self.run_check("tree")
        self.assertEqual(code, 1, said)
        self.assertIn("secret: a.txt:1", said)

    def test_very_many_known_commits(self):
        """More than a command line holds."""
        base = self.git("rev-parse", "HEAD").stdout.decode().strip()
        new = self.commit({"a.txt": "a"})
        made = "".join(
            f"commit refs/heads/many\ncommitter a <{MINE}> {number} +0000\ndata 0\n" + (f"from {base}\n" if not number else "")
            for number in range(60_000)
        )
        subprocess.run(["git", "fast-import", "--quiet"], cwd=self.repo, input=made.encode(), check=True, env=self.environment())
        known = self.git("rev-list", "many").stdout.decode().split()
        self.assertGreater(len(set(known)), 60_000)
        with mock.patch.dict(os.environ, self.environment(), clear=True):
            git = check.Git(str(self.repo))
            git.has = lambda name: True
            self.assertEqual(check.Check(git).pushed(new, known), 1)


class Encodings(Repository):
    def test_chinese_beside_a_zero_byte(self):
        for code, term in (("cp950", "某某銀行"), ("gb18030", "某某银行")):
            for content in (f"本公司是{term}。".encode(code) + b"\0", b"\0\0" + f"本公司是{term}。\n".encode(code)):
                with self.subTest(code, content=content[:2]), self.undone():
                    self.commit({"a.bin": content})
                    self.refused("private-term 1: a.bin:1", FAST_PRIVATE_TERMS=term)

    def test_names_of_branches_in_another_system_encoding(self):
        self.commit({"a.txt": "a"})
        more = {"PYTHONIOENCODING": "cp950", "FAST_PRIVATE_TERMS": "某某銀行"}
        self.passes("HEAD:測試分支", **more)
        # A wide space is part of a name, not the end of it.
        self.passes("HEAD:測試\u3000分支", **more)
        self.commit({"b.txt": "b"})
        self.refused("private-term 1: a branch name", "HEAD:某某銀行", **more)

    def commit_of(self, name):
        """A commit with a file of that name, made without the file system, which may not take the bytes."""
        def made(*line, given=None):
            done = subprocess.run(["git", *line], cwd=self.repo, input=given, capture_output=True, check=True, env=self.environment())
            return done.stdout.decode().strip()

        blob = made("hash-object", "-w", "--stdin", given=b"a")
        tree = made("mktree", "-z", given=f"100644 blob {blob}\t".encode() + name + b"\0")
        self.git("update-ref", "refs/heads/main", made("commit-tree", "-p", "HEAD", "-m", "a", tree))

    def test_names_of_files_in_another_encoding(self):
        for code, term in (("cp950", "某某銀行"), ("gb18030", "某某银行")):
            with self.subTest(code), self.undone():
                self.commit_of(f"{term}.txt".encode(code))
                more = {"FAST_PRIVATE_TERMS": term}
                said = self.refused("private-term 1: a file name in commit", **more)
                self.assertNotIn(".txt", said)
                code_, said = self.run_check("tree", **more)
                self.assertEqual(code_, 1, said)
                self.assertIn("private-term 1: a file name in the tree", said)
        # Such a name is not refused for itself.
        self.commit_of("測試.txt".encode("cp950"))
        self.passes(FAST_PRIVATE_TERMS="某某銀行")

    @unittest.skipUnless(sys.platform.startswith("linux"), "other systems do not take such bytes in a name")
    def test_names_of_branches_in_another_encoding(self):
        self.commit({"a.txt": "a"})
        name = os.fsdecode("某某銀行".encode("cp950"))
        line = ["git", "push", "origin", f"HEAD:refs/heads/{name}"]
        done = subprocess.run(line, cwd=self.repo, capture_output=True, env=self.environment(FAST_PRIVATE_TERMS="某某銀行"))
        self.assertNotEqual(done.returncode, 0)
        self.assertIn(b"public-check: private-term 1: a branch name", done.stderr)
        self.git("branch", name)
        code, said = self.run_check("history", FAST_PRIVATE_TERMS="某某銀行")
        self.assertEqual(code, 1, said)
        self.assertIn("private-term 1: a branch or tag name", said)

    def test_a_local_name_with_spaces(self):
        self.commit({"a.txt": "a"}, message="two words")
        self.passes("HEAD^{/two words}:refs/heads/new")


class Cells(Repository):
    def test_neighbours_do_not_run_together(self):
        cases = {
            "private-address": ("1", ADDRESS),
            "home-folder": ("see", HOMES[0] + "wang"),
            "secret": ("AKIA" + "A1B2" * 4, "next"),
            "private-term 1": ("the", "acme"),
        }
        for rule, cells in cases.items():
            with self.subTest(rule), self.undone():
                with zipfile.ZipFile(self.repo / "a.xlsx", "w") as out:
                    out.writestr("xl/a.xml", "".join(f"<c><t>{cell}</t></c>" for cell in cells))
                self.commit({})
                said = self.refused(f"{rule}: a.xlsx!xl/a.xml:1", FAST_PRIVATE_TERMS="Acme")
                self.assertEqual(said.count(f"public-check: {rule}:"), 1)

    def test_next_to_chinese(self):
        text = f"寄給{PERSON}。主機{HOST}，位址{ADDRESS}。金鑰{KEYS[3]}中，資料在{HOMES[0]}王小明"
        self.commit({"a.txt": text})
        said = self.refused("email: a.txt:1")
        for rule in ("private-host", "private-address", "secret", "home-folder"):
            self.assertIn(f"public-check: {rule}: a.txt:1", said)


class Binary(Repository):
    def test_a_file_of_mostly_zeros_is_still_to_look_at(self):
        self.commit({"a.bin": b"\x89AB\0" + b"\0" * 4000})
        self.assertIn("look at it yourself", self.passes())


class TermList(unittest.TestCase):
    def test_a_mark_before_the_list(self):
        for text in ("\ufeffzorblax\nnightowl", "\ufeff\ufeffzorblax\nnightowl"):
            with self.subTest(text=text), mock.patch.dict(os.environ, {"FAST_PRIVATE_TERMS": text}):
                self.assertEqual(check.read_terms(None), ["zorblax", "nightowl"])
            WORK.mkdir(parents=True, exist_ok=True)
            file = RUN / "marked-terms.txt"
            file.write_text(text, "utf-8")
            named = {"FAST_PRIVATE_TERMS": "", "FAST_PRIVATE_TERMS_FILE": str(file)}
            with self.subTest("file", text=text), mock.patch.dict(os.environ, named):
                self.assertEqual(check.read_terms(None), ["zorblax", "nightowl"])


class Terms(Repository):
    def test_the_file_beside_the_repository(self):
        (self.place / "private-terms.txt").write_text("# names\n\n王小明\nAcme\nBig  Bank\n", "utf-8")
        for number, text in ((1, "問王小明"), (2, "the ACME way"), (3, "big\nbank")):
            with self.subTest(text), self.undone():
                self.commit({"a.txt": text})
                said = self.refused(f"private-term {number}: a.txt:1")
                self.assertNotIn(text, said)
        for text in ("someAcmeClient", "ACMEClient", "acme_client", "Acme2"):
            with self.subTest(text), self.undone():
                self.commit({"a.txt": text})
                self.refused("private-term 2: a.txt:1")
        self.commit({"a.txt": "acmeology ACMES tacme"})
        self.assertIn("3 private terms", self.passes())

    def test_a_word_after_capitals(self):
        (self.place / "private-terms.txt").write_text("Acme\n", "utf-8")
        self.commit({"a.txt": "HTTPAcme"})
        self.refused("private-term 1: a.txt:1")

    def test_names_of_files_branches_and_authors(self):
        terms = {"FAST_PRIVATE_TERMS": "someone"}
        self.commit({})
        self.refused("private-term 1: commit", **terms)
        terms = {"FAST_PRIVATE_TERMS": "acme"}
        self.refused("private-term 1: a branch name", "HEAD:acme", **terms)
        # A file under a new name is no new object.
        self.git("mv", "README.md", "acme.md")
        self.commit({})
        self.assertNotIn("acme", self.refused("private-term 1: a file name", **terms).replace(str(self.place), ""))

    def test_a_missing_list_that_was_asked_for_is_an_error(self):
        self.commit({"a.txt": "a"})
        code, said = self.push(FAST_PRIVATE_TERMS_FILE=str(self.place / "none.txt"))
        self.assertNotEqual(code, 0)
        self.assertIn("names no file", said)


class AllowFile(Repository):
    def test_one_place_only(self):
        found = "10." + "1.2.3"
        self.commit({".public-check-allow": "private-address tests/* 10\\.1\\.2\\.3\n", "tests/a.txt": found})
        self.passes()
        self.commit({"b.txt": f"also {found}"})
        self.refused("private-address: b.txt:1")

    def test_only_what_is_pushed_counts(self):
        self.commit({"a.txt": "10." + "1.2.3"})
        (self.repo / ".public-check-allow").write_text("private-address * .*\n")
        self.refused("private-address: a.txt:1")

    def test_private_terms_have_no_exception(self):
        self.commit({".public-check-allow": "private-term * .*\n"})
        code, said = self.push()
        self.assertNotEqual(code, 0)
        self.assertIn("line 1 is not understood", said)

    def test_reviewed_history(self):
        old = self.commit({"a.txt": SAMPLE})
        self.commit({"a.txt": "clean", ".public-check-allow": f"reviewed {old}\n"})
        self.passes()
        self.commit({"b.txt": SAMPLE})
        self.refused("secret: b.txt:1")


class ByHand(Repository):
    def test_tree(self):
        self.commit({"a.txt": SAMPLE, "c.txt": SAMPLE})
        code, said = self.run_check("tree")
        self.assertEqual(code, 1)
        self.assertIn("secret: a.txt:1", said)
        self.assertIn("secret: c.txt:1", said)
        self.commit({"a.txt": "a", "c.txt": "c"})
        code, said = self.run_check("tree")
        self.assertEqual((code, "3 files, nothing found" in said), (0, True), said)
        self.assertEqual(self.run_check("tree", "HEAD~1")[0], 1)

    def test_history(self):
        old = self.commit({"a.txt": SAMPLE})
        self.commit({"a.txt": "a", ".public-check-allow": f"reviewed {old}\n"})
        code, said = self.run_check("history")
        self.assertEqual(code, 1)
        self.assertIn("secret: a.txt:1", said)

    def test_names_of_branches_and_tags(self):
        self.git("tag", "acme")
        code, said = self.run_check("history", FAST_PRIVATE_TERMS="acme")
        self.assertEqual(code, 1)
        self.assertIn("private-term 1: a branch or tag name", said)


class Actions(Repository):
    def run_event(self, name, event, **more):
        file = self.place / "event.json"
        file.write_text(json.dumps(event), "utf-8")
        more |= {"GITHUB_EVENT_NAME": name, "GITHUB_EVENT_PATH": str(file)}
        return subprocess.run([sys.executable, str(HERE / "check.py"), "github"], cwd=self.repo, capture_output=True, text=True, encoding="utf-8", env=self.environment(**more))

    def pull(self, title="t", body="b"):
        base, head = (self.git("rev-parse", name).stdout.decode().strip() for name in ("origin/main", "HEAD"))
        return {"pull_request": {"title": title, "body": body, "head": {"sha": head, "ref": "x"}, "base": {"sha": base}}}

    def test_a_pull_request(self):
        self.commit({"a.txt": "a"})
        self.assertEqual(self.run_event("pull_request", self.pull()).returncode, 0)
        self.assertEqual(self.run_event("pull_request", self.pull(body=None)).returncode, 0)
        self.assertEqual(self.run_event("pull_request", self.pull(body=PERSON)).returncode, 1)
        self.commit({"a.txt": SAMPLE})
        self.commit({"a.txt": "a"})
        self.assertEqual(self.run_event("pull_request", self.pull()).returncode, 1)

    def test_the_title_and_the_branch_of_a_pull_request(self):
        self.commit({"a.txt": "a"})
        for where, event in (("title or description", self.pull(title=PERSON)), ("a branch name", self.pull())):
            if where == "a branch name":
                event["pull_request"]["head"]["ref"] = PERSON
            with self.subTest(where):
                done = self.run_event("pull_request", event)
                self.assertEqual(done.returncode, 1, done.stderr)
                self.assertIn(where, done.stderr)
                self.assertNotIn(PERSON, done.stderr)
        after = self.git("rev-parse", "HEAD").stdout.decode().strip()
        event = {"ref": f"refs/heads/{PERSON}", "before": after, "after": after, "repository": {"default_branch": "main"}}
        done = self.run_event("push", event)
        self.assertIn("email: a branch name", done.stderr)

    def test_a_push(self):
        before = self.git("rev-parse", "HEAD").stdout.decode().strip()
        after = self.commit({"a.txt": SAMPLE})
        event = {"ref": "refs/heads/x", "before": before, "after": after, "repository": {"default_branch": "main"}}
        self.assertEqual(self.run_event("push", event).returncode, 1)
        self.assertEqual(self.run_event("push", event | {"before": "0" * 40}).returncode, 1)
        # The commit before a forced push is not there any more.
        self.assertEqual(self.run_event("push", event | {"before": "1" * 40}).returncode, 1)
        self.assertEqual(self.run_event("push", event | {"after": "0" * 40}).returncode, 0)
        self.assertEqual(self.run_event("push", event | {"before": after}).returncode, 0)
        # The first push of main itself has nothing to compare with.
        first = event | {"ref": "refs/heads/main", "before": "0" * 40}
        self.git("update-ref", "refs/remotes/origin/main", after)
        self.assertEqual(self.run_event("push", first).returncode, 1)


if __name__ == "__main__":
    unittest.main()
