"""Each test makes a small repository and really runs the hook or the check in it."""

import json
import os
import shutil
import subprocess
import sys
import unittest
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
WORK = HERE.parent / "artifacts" / "public-check"
MINE = "1+someone@users.noreply.github.com"
# Made up here, and put together only when the tests run: neither has ever opened anything.
MADE_UP = "a1B2"
FIRST_LINE = " ".join(("-----BEGIN", "RSA", "PRIVATE", "KEY-----"))
SAMPLE = "_".join(("ghp", MADE_UP * 9))
# Put together here as well, so that the check does not stop on its own tests.
PERSON = "wang.xiaoming" + "@" + "somecompany.com"


class Repository(unittest.TestCase):
    def setUp(self):
        self.place = WORK / self.id().rsplit(".", 1)[-1]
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
        self.hook.write_text(f'#!/bin/sh\nexec "{sys.executable}" "{HERE / "check.py"}" pre-push\n')
        self.hook.chmod(0o755)

    def environment(self, email=MINE, **more):
        clean = {k: v for k, v in os.environ.items() if not k.startswith(("GIT_", "GITHUB_", "FAST_"))}
        names = {f"GIT_{who}_{what}": value for who in ("AUTHOR", "COMMITTER") for what, value in (("NAME", "someone"), ("EMAIL", email))}
        return clean | names | {"GIT_CONFIG_GLOBAL": os.devnull, "GIT_CONFIG_SYSTEM": os.devnull} | more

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
            "home-folder": "/Us" + "ers/wang/notes",
            "project-link": "https://claude" + ".ai/code/project/abc",
        }
        for rule, text in cases.items():
            with self.subTest(rule):
                self.commit({f"{rule}.txt": f"see {text} there"})
                self.refused(f"{rule}: {rule}.txt:1")
                self.git("reset", "-q", "--hard", "origin/main")
        self.commit({"b.txt": "C:\\\\Us" + "ers\\\\wang\\\\a"})
        self.refused("home-folder: b.txt:1")

    def test_a_private_mail_address_of_the_author_is_refused(self):
        self.commit({"a.txt": "a"}, email=PERSON)
        self.assertNotIn(PERSON, self.refused("commit-email: commit"))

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
            with self.subTest(name):
                self.commit({name: "x"})
                self.refused(f"file-name: {name}")
                self.git("reset", "-q", "--hard", "origin/main")

    def test_deleting_a_branch_passes(self):
        self.passes("HEAD:other")
        self.passes(":other")

    def test_big5_and_utf16(self):
        terms = {"FAST_PRIVATE_TERMS": "某某銀行"}
        for code in ("cp950", "utf-16"):
            with self.subTest(code):
                self.commit({"a.txt": "本公司是某某銀行。\r\n".encode(code)})
                self.refused("private-term 1: a.txt:1", **terms)
                self.git("reset", "-q", "--hard", "origin/main")

    def test_the_replacement_character_is_still_utf8(self):
        text = "不信任\n\ufffd"
        self.assertIn("涓", text.encode().decode("gb18030", "replace"))
        self.commit({"a.txt": text})
        self.passes(FAST_PRIVATE_TERMS="涓")

    def test_office_files(self):
        def package(name, parts):
            file = self.repo / name
            with zipfile.ZipFile(file, "w", zipfile.ZIP_DEFLATED) as out:
                for part, text in parts.items():
                    out.writestr(part, text)

        package("person.docx", {"docProps/core.xml": "<a><dc:creator>王小明</dc:creator></a>"})
        self.commit({})
        self.refused("author: person.docx")
        self.git("reset", "-q", "--hard", "origin/main")
        package("term.docx", {"word/document.xml": "<w:t>某某</w:t></w:r><w:r><w:t>銀行</w:t>"})
        self.commit({})
        self.refused("private-term 1: term.docx", FAST_PRIVATE_TERMS="某某銀行")
        self.git("reset", "-q", "--hard", "origin/main")
        self.commit({"broken.docx": "no zip"})
        self.refused("unreadable: broken.docx")

    def test_a_picture_is_named_for_a_person_to_look_at(self):
        self.commit({"a.png": b"\x89PNG\r\n\x1a\n\0\0\0"})
        self.assertIn("look at it yourself", self.passes())


class Terms(Repository):
    def test_the_file_beside_the_repository(self):
        (self.place / "private-terms.txt").write_text("# names\n\n王小明\nAcme\nBig  Bank\n", "utf-8")
        for number, text in ((1, "問王小明"), (2, "the ACME way"), (3, "big\nbank")):
            with self.subTest(text):
                self.commit({"a.txt": text})
                said = self.refused(f"private-term {number}: a.txt:1")
                self.assertNotIn(text, said)
                self.git("reset", "-q", "--hard", "origin/main")
        self.commit({"a.txt": "acmeology"})
        self.assertIn("3 private terms", self.passes())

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


class Actions(Repository):
    def run_event(self, name, event, **more):
        file = self.place / "event.json"
        file.write_text(json.dumps(event), "utf-8")
        more |= {"GITHUB_EVENT_NAME": name, "GITHUB_EVENT_PATH": str(file)}
        return subprocess.run([sys.executable, str(HERE / "check.py"), "github"], cwd=self.repo, capture_output=True, text=True, env=self.environment(**more))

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
