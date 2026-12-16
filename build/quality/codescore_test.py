#!/usr/bin/env python3
"""Tests of the codescore gate on small git repositories: which methods a change touches, what each is compared
with, and when the gate fails. Run: build/quality/codescore.sh --test (selftest.sh runs it)."""
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
TOOL = ["dotnet", str(HERE / "codescore" / "bin" / "Release" / "net10.0" / "codescore.dll")]   # codescore.sh builds it

SIMPLE = "    public int {name}(int a) {{ return a; }}\n"
# Cognitive complexity 21 (six nested ifs), nesting 6, over both limits.
DEEP = ("    public int {name}(int a{extra})\n    {{\n"
        "        if (a > 0) {{ if (a > 1) {{ if (a > 2) {{ if (a > 3) {{ if (a > 4) {{ if (a > 5) {{ return 1; }} }} }} }} }} }}\n"
        "{more}        return 0;\n    }}\n")


def cls(name, *methods):
    return f"public class {name}\n{{\n" + "\n".join(methods) + "}\n"


class Repo:
    def __init__(self, files):
        self.dir = Path(tempfile.mkdtemp(prefix="codescore-test-"))
        self.git("init", "-q", "-b", "main")
        self.write(files)
        self.commit("base")
        self.git("checkout", "-q", "-b", "work")

    def git(self, *args):
        subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", *args],
                       cwd=self.dir, check=True, capture_output=True)

    def write(self, files):
        for path, content in files.items():
            p = self.dir / path
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text(content, encoding="utf-8")

    def commit(self, message):
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message, "--allow-empty")

    def gate(self, *args):
        r = subprocess.run([*TOOL, "gate", "--base", "main", *args], cwd=self.dir, capture_output=True, text=True)
        return r.returncode, r.stdout


class GateTests(unittest.TestCase):
    def test_only_the_touched_method_is_reported(self):
        repo = Repo({"src/A.cs": cls("A", SIMPLE.format(name="One"), DEEP.format(name="Two", extra="", more=""))})
        repo.write({"src/A.cs": cls("A", "    public int One(int a) { return a > 0 ? a : 0; }\n",
                                    DEEP.format(name="Two", extra="", more=""))})
        code, out = repo.gate()
        self.assertEqual(code, 0, out)
        self.assertIn("1 touched methods: 1 worse", out)
        self.assertIn("`A.One`", out)
        self.assertNotIn("A.Two", out)                      # over the limits, but the change did not touch it

    def test_a_new_method_over_a_limit_fails(self):
        repo = Repo({"src/A.cs": cls("A", SIMPLE.format(name="One"))})
        repo.write({"src/A.cs": cls("A", SIMPLE.format(name="One"), DEEP.format(name="Two", extra="", more=""))})
        code, out = repo.gate()
        self.assertEqual(code, 1, out)
        self.assertIn("over limit: `A.Two` cognitive 21 > 15", out)
        self.assertIn("over limit: `A.Two` nesting 6 > 4", out)

    def test_an_old_method_over_a_limit_fails_only_when_that_metric_rises(self):
        repo = Repo({"src/A.cs": cls("A", DEEP.format(name="Two", extra="", more=""))})
        repo.write({"src/A.cs": cls("A", DEEP.format(name="Two", extra="", more="        a++;\n"))})
        code, out = repo.gate()
        self.assertEqual(code, 0, out)                      # one more line: lines rose, no limited metric did
        self.assertIn("1 worse", out)
        repo.write({"src/A.cs": cls("A", DEEP.format(name="Two", extra="", more="        if (a > 9) { a++; }\n"))})
        code, out = repo.gate()
        self.assertEqual(code, 1, out)
        self.assertIn("cognitive 22 > 15", out)
        self.assertNotIn("nesting 6 > 4", out)              # nesting is over its limit, and did not rise

    def test_overloads_are_compared_with_their_own_earlier_version(self):
        base = cls("A", DEEP.format(name="F", extra="", more=""), "    public int F(string s) { return 0; }\n")
        head = cls("A", DEEP.format(name="F", extra="", more=""), "    public int F(string s) { return s == null ? 0 : 1; }\n")
        repo = Repo({"src/A.cs": base})
        repo.write({"src/A.cs": head})
        code, out = repo.gate()
        self.assertEqual(code, 0, out)
        self.assertIn("`A.F(string)` | 0 → 1", out)         # compared with F(string), not with the deep F(int)
        self.assertNotIn("A.F(int)", out)

    def test_a_changed_parameter_list_is_still_the_same_method(self):
        repo = Repo({"src/A.cs": cls("A", DEEP.format(name="Two", extra="", more=""))})
        repo.write({"src/A.cs": cls("A", DEEP.format(name="Two", extra=", int b", more=""))})
        code, out = repo.gate()
        self.assertEqual(code, 0, out)                      # not "new": cognitive 21 was there before
        self.assertIn("1 worse", out)
        self.assertNotIn("| new |", out)

    def test_a_renamed_file_is_compared_with_the_old_path(self):
        repo = Repo({"src/A.cs": cls("A", DEEP.format(name="Two", extra="", more=""), SIMPLE.format(name="One"))})
        repo.git("mv", "src/A.cs", "src/B.cs")
        repo.write({"src/B.cs": cls("A", DEEP.format(name="Two", extra="", more="        a++;\n"), SIMPLE.format(name="One"))})
        repo.commit("rename")
        code, out = repo.gate()
        self.assertEqual(code, 0, out)
        self.assertIn("1 touched methods: 1 worse", out)

    def test_a_method_moved_to_another_file_is_not_new(self):
        repo = Repo({"src/A.cs": cls("A", DEEP.format(name="Two", extra="", more=""), SIMPLE.format(name="One")),
                     "src/B.cs": cls("A", SIMPLE.format(name="Three"))})
        repo.write({"src/A.cs": cls("A", SIMPLE.format(name="One")),
                    "src/B.cs": cls("A", SIMPLE.format(name="Three"), DEEP.format(name="Two", extra="", more=""))})
        code, out = repo.gate()
        self.assertEqual(code, 0, out)
        self.assertIn("1 touched methods: 1 same", out)

    def test_a_deletion_touches_only_the_method_it_is_in(self):
        two = "    public int Two(int a)\n    {\n        a++;\n        a--;\n        return a;\n    }\n"
        repo = Repo({"src/A.cs": cls("A", SIMPLE.format(name="One"), two, SIMPLE.format(name="Three"))})
        repo.write({"src/A.cs": cls("A", SIMPLE.format(name="One"), two.replace("        a--;\n", ""), SIMPLE.format(name="Three"))})
        code, out = repo.gate()
        self.assertEqual(code, 0, out)
        self.assertIn("1 touched methods: 1 better", out)
        self.assertIn("`A.Two`", out)

    def test_a_removed_method_and_a_deleted_file_are_reported_and_pass(self):
        repo = Repo({"src/A.cs": cls("A", SIMPLE.format(name="One"), DEEP.format(name="Two", extra="", more="")),
                     "src/B.cs": cls("B", SIMPLE.format(name="Gone"))})
        repo.write({"src/A.cs": cls("A", SIMPLE.format(name="One"))})
        (repo.dir / "src/B.cs").unlink()
        code, out = repo.gate()
        self.assertEqual(code, 0, out)
        self.assertIn("2 removed", out)

    def test_a_new_untracked_file_is_scored(self):
        repo = Repo({"src/A.cs": cls("A", SIMPLE.format(name="One"))})
        repo.write({"src/New.cs": cls("N", DEEP.format(name="Two", extra="", more=""))})
        code, out = repo.gate()
        self.assertEqual(code, 1, out)
        self.assertIn("`N.Two`", out)

    def test_a_change_in_a_local_function_shows_the_local_function(self):
        outer = ("    public int Outer(int a)\n    {\n        int Inner(int x)\n        {\n            return x;\n        }\n"
                 "        return Inner(a);\n    }\n")
        repo = Repo({"src/A.cs": cls("A", outer)})
        repo.write({"src/A.cs": cls("A", outer.replace("return x;", "return x > 0 ? x : 0;"))})
        code, out = repo.gate()
        self.assertEqual(code, 0, out)
        self.assertIn("`A.Outer.Inner` | 0 → 1", out)
        self.assertNotIn("`A.Outer` |", out)                # the numbers of Outer did not change

    def test_a_file_that_does_not_parse_gives_no_answer(self):
        repo = Repo({"src/A.cs": cls("A", SIMPLE.format(name="One"))})
        repo.write({"src/A.cs": "public class A\n{\n    public int One(int a) { return a +; }\n}\n"})
        code, out = repo.gate()
        self.assertEqual(code, 3, out)
        self.assertIn("not scored: src/A.cs:3", out)

    def test_files_outside_the_scope_and_other_languages_are_ignored(self):
        repo = Repo({"src/A.cs": cls("A", SIMPLE.format(name="One")), "tests/T.cs": cls("T", SIMPLE.format(name="One"))})
        repo.write({"tests/T.cs": cls("T", DEEP.format(name="Two", extra="", more="")), "src/notes.md": "x\n"})
        code, out = repo.gate()
        self.assertEqual(code, 0, out)
        self.assertIn("0 changed C# files", out)
        code, out = repo.gate("src", "tests")
        self.assertEqual(code, 1, out)

    def test_the_largest_source_file_is_checked_in_under_a_second(self):
        big = max((HERE.parent.parent / "src").rglob("*.cs"), key=lambda p: p.stat().st_size, default=None)
        if big is None:
            self.skipTest("no src folder")
        repo = Repo({"src/Big.cs": big.read_text(encoding="utf-8")})
        lines = big.read_text(encoding="utf-8").split("\n")
        lines[len(lines) // 2] += " // touched"
        repo.write({"src/Big.cs": "\n".join(lines)})
        started = time.perf_counter()
        code, out = repo.gate()
        elapsed = time.perf_counter() - started
        self.assertIn(code, (0, 1), out)
        self.assertLess(elapsed, 1.0, f"the gate took {elapsed:.2f} s on {big.name}")


if __name__ == "__main__":
    unittest.main()
