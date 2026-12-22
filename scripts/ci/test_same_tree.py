"""Offline tests for same_tree.py. Run: python3 -m unittest discover -s scripts/ci"""

import copy
import json
import os
import re
import stat
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE))

import same_tree  # noqa: E402

# Recorded from the merge of #418 (only the fields the script reads).
RECORDED = json.loads((HERE / "testdata" / "pr418.json").read_text(encoding="utf-8"))
REPO = RECORDED["repo"]
SHA = RECORDED["sha"]
BEFORE = RECORDED["before"]
HEAD = RECORDED["head"]
COMMIT = f"repos/{REPO}/git/commits/{SHA}"
PULLS = f"repos/{REPO}/commits/{SHA}/pulls?per_page=100"
HEAD_COMMIT = f"repos/{REPO}/git/commits/{HEAD}"
COMPARE = f"repos/{REPO}/compare/{BEFORE}...{HEAD}?per_page=1"
RUNS = f"repos/{REPO}/commits/{HEAD}/check-runs?filter=latest&per_page=100&page="


def push_env(**changes):
    env = {
        "GITHUB_EVENT_NAME": "push",
        "GITHUB_REF": "refs/heads/main",
        "GITHUB_WORKFLOW_REF": f"{REPO}/.github/workflows/ci.yml@refs/heads/main",
        "GITHUB_REPOSITORY": REPO,
        "GITHUB_SHA": SHA,
        "PUSH_BEFORE": BEFORE,
    }
    env.update(changes)
    return env


class DecisionTests(unittest.TestCase):
    def setUp(self):
        self.answers = copy.deepcopy(RECORDED["answers"])

    def api(self, path):
        if path not in self.answers:
            raise same_tree.ApiError(f"no recorded answer for {path}")
        return self.answers[path]

    def decide(self, **changes):
        return same_tree.decide(push_env(**changes), self.api)

    def assert_runs(self, decision, because):
        self.assertFalse(decision.skip, decision.reason)
        self.assertIn(because, decision.reason)

    def pull(self):
        return self.answers[PULLS][0]

    def runs(self):
        return self.answers[RUNS + "1"]["check_runs"]

    def run_named(self, name):
        return next(r for r in self.runs() if r["name"] == name)

    def add_run(self, **run):
        page = self.answers[RUNS + "1"]
        page["check_runs"].append(run)
        page["total_count"] += 1

    def test_same_tree_and_all_green_skips(self):
        d = self.decide()
        self.assertTrue(d.skip, d.reason)
        self.assertEqual(418, d.pr)
        self.assertEqual(RECORDED["answers"][COMMIT]["tree"]["sha"], d.tree)
        self.assertIn(f"skipped because tree {d.tree} passed in PR #418", d.reason)
        self.assertEqual(f"https://github.com/{REPO}/pull/418/checks", d.url)

    def test_a_red_check_runs(self):
        for conclusion in ("failure", "cancelled", "timed_out", "skipped", "neutral", "action_required", "stale", None):
            with self.subTest(conclusion):
                self.setUp()
                self.run_named("linux (tv-a)")["conclusion"] = conclusion
                self.assert_runs(self.decide(), "linux (tv-a)")

    def test_a_pending_check_runs(self):
        self.run_named("pack").update(status="in_progress", conclusion=None)
        self.assert_runs(self.decide(), "pack")

    def test_a_missing_check_runs(self):
        for name in same_tree.REQUIRED_CHECKS:
            with self.subTest(name):
                self.setUp()
                page = self.answers[RUNS + "1"]
                page["check_runs"] = [r for r in page["check_runs"] if r["name"] != name]
                page["total_count"] = len(page["check_runs"])
                self.assert_runs(self.decide(), name)

    def test_a_check_from_another_app_does_not_count(self):
        self.run_named("format")["app"] = {"slug": "someone-else"}
        self.assert_runs(self.decide(), "format")

    def test_the_latest_of_two_runs_of_a_name_decides(self):
        old = self.run_named("format")
        self.add_run(**{**old, "id": old["id"] - 1, "conclusion": "failure"})
        self.assertTrue(self.decide().skip)
        self.add_run(**{**old, "id": old["id"] + 1, "conclusion": "failure"})
        self.assert_runs(self.decide(), "format")

    def test_more_than_100_check_runs_are_all_read(self):
        page = self.answers[RUNS + "1"]
        everything = page["check_runs"]
        filler = [{**everything[0], "name": f"extra {i}", "id": i} for i in range(100)]
        total = len(filler) + len(everything)
        self.answers[RUNS + "1"] = {"total_count": total, "check_runs": filler}
        self.answers[RUNS + "2"] = {"total_count": total, "check_runs": everything}
        self.assertTrue(self.decide().skip)

    def test_a_short_list_of_check_runs_runs(self):
        self.answers[RUNS + "1"]["total_count"] += 1
        self.answers[RUNS + "2"] = {"total_count": self.answers[RUNS + "1"]["total_count"], "check_runs": []}
        self.assert_runs(self.decide(), "check runs")

    def test_a_different_tree_runs(self):
        self.answers[HEAD_COMMIT]["tree"]["sha"] = "0" * 40
        self.assert_runs(self.decide(), "different tree")

    def test_a_pull_request_that_was_behind_main_runs(self):
        for status in ("behind", "diverged", "identical"):
            with self.subTest(status):
                self.answers[COMPARE]["status"] = status
                self.assert_runs(self.decide(), "up to date")

    def test_no_pull_request_runs(self):
        self.answers[PULLS] = []
        self.assert_runs(self.decide(), "no single pull request")

    def test_two_pull_requests_for_one_commit_run(self):
        self.answers[PULLS].append({**self.pull(), "number": 999})
        self.assert_runs(self.decide(), "no single pull request")

    def test_a_pull_request_that_did_not_make_this_commit_runs(self):
        for change in ({"merged_at": None}, {"merge_commit_sha": "1" * 40}, {"base": {"ref": "release"}}):
            with self.subTest(change):
                self.setUp()
                self.pull().update(change)
                self.assert_runs(self.decide(), "not merged into main as this commit")

    def test_a_fork_pull_request_runs(self):
        for repo in ({"full_name": "someone/Verifiable.NET"}, None):
            with self.subTest(repo):
                self.pull()["head"]["repo"] = repo
                self.assert_runs(self.decide(), "fork")

    def test_a_direct_push_of_the_head_runs(self):
        self.pull()["head"]["sha"] = SHA
        self.assert_runs(self.decide(), "pushed directly")

    def test_a_rebase_of_several_commits_or_a_force_push_runs(self):
        for before in ("2" * 40, "0" * 40, ""):
            with self.subTest(before):
                self.assert_runs(self.decide(PUSH_BEFORE=before), "one commit")

    def test_an_api_error_on_any_call_runs(self):
        for path in list(self.answers):
            with self.subTest(path):
                self.setUp()
                del self.answers[path]
                self.assert_runs(self.decide(), "could not decide")

    def test_an_answer_of_the_wrong_shape_runs(self):
        for path in list(self.answers):
            for junk in ({}, [], None, {"message": "API rate limit exceeded"}):
                with self.subTest((path, junk)):
                    self.setUp()
                    self.answers[path] = junk
                    self.assertFalse(self.decide().skip)

    def test_a_release_call_runs(self):
        # In a called workflow the event, ref and workflow ref are the caller's: release.yml on a tag or by hand.
        workflow = f"{REPO}/.github/workflows/release.yml"
        for changes in (
            {"GITHUB_REF": "refs/tags/v1.0.0", "GITHUB_WORKFLOW_REF": f"{workflow}@refs/tags/v1.0.0"},
            {"GITHUB_WORKFLOW_REF": f"{workflow}@refs/heads/main"},
            {"GITHUB_EVENT_NAME": "workflow_dispatch", "GITHUB_WORKFLOW_REF": f"{workflow}@refs/heads/main"},
        ):
            with self.subTest(changes):
                self.assertFalse(self.decide(**changes).skip)

    def test_only_a_push_to_main_can_skip(self):
        for changes in (
            {"GITHUB_EVENT_NAME": "workflow_dispatch"},
            {"GITHUB_EVENT_NAME": "pull_request"},
            {"GITHUB_EVENT_NAME": "schedule"},
            {"GITHUB_REF": "refs/heads/other"},
        ):
            with self.subTest(changes):
                self.answers = {}
                self.assert_runs(self.decide(**changes), "push to main")


class CommandTests(unittest.TestCase):
    """The script as the workflow runs it, with a fake gh on PATH."""

    def run_script(self, fake_gh, **changes):
        with tempfile.TemporaryDirectory() as tmp:
            gh = Path(tmp, "gh")
            gh.write_text(f"#!{sys.executable}\n{fake_gh}", encoding="utf-8")
            gh.chmod(gh.stat().st_mode | stat.S_IXUSR)
            output, summary = Path(tmp, "output"), Path(tmp, "summary")
            env = {
                **os.environ,
                **push_env(**changes),
                "PATH": f"{tmp}{os.pathsep}{os.environ['PATH']}",
                "GITHUB_OUTPUT": str(output),
                "GITHUB_STEP_SUMMARY": str(summary),
            }
            done = subprocess.run(
                [sys.executable, str(HERE / "same_tree.py")], env=env, capture_output=True, text=True, check=True
            )
            return done.stdout, output.read_text(encoding="utf-8"), summary.read_text(encoding="utf-8")

    def test_skip_is_written_with_the_reason_and_a_link(self):
        fake = (
            "import json, sys\n"
            f"answers = json.loads({json.dumps(json.dumps(RECORDED['answers']))})\n"
            "print(json.dumps(answers[sys.argv[-1]]))\n"
        )
        stdout, output, summary = self.run_script(fake)
        self.assertIn("skip=true\n", output)
        self.assertIn("pr=418\n", output)
        self.assertIn("::notice title=Tests and pack skipped::skipped because tree ", stdout)
        self.assertIn(f"https://github.com/{REPO}/pull/418/checks", summary)

    def test_a_failing_gh_runs_everything(self):
        fake = "import sys\nsys.stderr.write('HTTP 403: rate limit\\nskip=true\\n')\nsys.exit(1)\n"
        stdout, output, summary = self.run_script(fake)
        self.assertEqual(["skip=false"], [line for line in output.splitlines() if line.startswith("skip=")])
        self.assertIn("could not decide", summary)


def jobs_of(workflow):
    """The jobs of a workflow file, as {job id: [lines of its block]}. Understands the layout of ci.yml and quality.yml."""
    jobs, current, inside = {}, None, False
    for line in (ROOT / ".github" / "workflows" / workflow).read_text(encoding="utf-8").splitlines():
        if re.match(r"\S", line):
            inside = line.rstrip() == "jobs:"
        elif inside and (m := re.match(r"  ([A-Za-z0-9_-]+):\s*$", line)):
            current = jobs.setdefault(m[1], [])
        elif inside and current is not None:
            current.append(line)
    return jobs


def key_of(block, key):
    return next((m[1] for line in block if (m := re.match(rf"    {key}: (.*)$", line))), None)


def check_names(job, block):
    name = key_of(block, "name") or job
    if not any(line.strip() == "matrix:" for line in block):
        return [name]
    values = [m.groups() for line in block if (m := re.match(r"          - ([a-z]+): (\S+)$", line))]
    if not values or "${{ matrix." not in name:
        raise AssertionError(f"job {job}: teach check_names this matrix")
    return [name.replace("${{ matrix.%s }}" % key, value) for key, value in values]


ONLY_WHEN_SKIPPED = "needs.same-tree.outputs.skip == 'true'"
ONLY_ON_MAIN = "github.event_name == 'push' && github.ref == 'refs/heads/main'"


class WorkflowTests(unittest.TestCase):
    def test_the_required_checks_are_the_jobs_a_pull_request_runs(self):
        names = []
        for workflow in ("ci.yml", "quality.yml"):
            for job, block in jobs_of(workflow).items():
                condition = key_of(block, "if")
                if condition in (ONLY_WHEN_SKIPPED, ONLY_ON_MAIN):
                    continue
                self.assertIn(
                    condition,
                    (
                        None,
                        "github.event_name == 'pull_request'",
                        "${{ !cancelled() && needs.same-tree.outputs.skip != 'true' }}",
                        "${{ always() && needs.same-tree.outputs.skip != 'true' }}",
                    ),
                    f"{workflow} job {job}: does it run on a pull request? Teach this test.",
                )
                names += check_names(job, block)
        self.assertEqual(sorted(names), sorted(same_tree.REQUIRED_CHECKS))

    def test_no_other_workflow_runs_on_a_pull_request(self):
        others = [
            path.name
            for path in (ROOT / ".github" / "workflows").iterdir()
            if re.search(r"^\s+pull_request(_target)?:", path.read_text(encoding="utf-8"), re.M)
        ]
        self.assertEqual(["ci.yml", "quality.yml"], sorted(others))

    def test_every_test_and_pack_job_waits_for_the_decision(self):
        for job, block in jobs_of("ci.yml").items():
            if job == "same-tree":
                self.assertEqual(ONLY_ON_MAIN, key_of(block, "if"))
                continue
            with self.subTest(job):
                self.assertRegex(key_of(block, "needs") or "", r"\bsame-tree\b")
                status = "always()" if job.startswith("verify-") else "!cancelled()"
                expected = (
                    ONLY_WHEN_SKIPPED
                    if job == "keep-caches"
                    else "${{ %s && needs.same-tree.outputs.skip != 'true' }}" % status
                )
                self.assertEqual(expected, key_of(block, "if"))

    def test_the_caches_kept_on_main_are_the_ones_the_test_jobs_use(self):
        def caches(jobs):
            found = set()
            for block in jobs:
                text = "\n".join(block)
                found |= set(re.findall(r"path: (\S+)\n\s+key: (.+)", text))
            return {(path, key) for path, key in found}

        jobs = jobs_of("ci.yml")
        tests = caches(block for job, block in jobs.items() if job != "keep-caches")
        kept = "\n".join(jobs["keep-caches"])
        for path, key in tests:
            os_name = key.split("-")[1]
            pattern = key.replace(f"-{os_name}-", "-${{ matrix.os }}-", 1)
            self.assertIn(os_name, ("linux", "windows", "macos"))
            install = "ps1" if os_name == "windows" else "sh"
            pattern = pattern.replace(
                f"'scripts/install-z3.{install}'",
                "format('scripts/install-z3.{0}', matrix.os == 'windows' && 'ps1' || 'sh')",
            )
            self.assertIn(f"path: {path}\n          key: {pattern}\n", kept + "\n")
        self.assertIn("os: [linux, windows, macos]", kept)

    def test_these_tests_run_in_a_required_check(self):
        pack = "\n".join(jobs_of("ci.yml")["pack"])
        self.assertIn("python3 -m unittest discover -s scripts/ci", pack)
        # A run by hand on a pull request's branch gives a newer "pack" than the pull request's: it must test too.
        step = pack.split("- name: Test the CI scripts\n")[1].split("- name:")[0]
        self.assertIn("if: github.event_name != 'push'\n", step)
        self.assertIn("pack", same_tree.REQUIRED_CHECKS)

    def test_a_job_skipped_inside_ci_does_not_skip_the_publish_job(self):
        condition = key_of(jobs_of("release.yml")["publish"], "if")
        self.assertEqual("${{ !cancelled() && needs.ci.result == 'success' }}", condition)

    def test_release_grants_what_the_decision_job_asks_for(self):
        def permissions(block):
            text = "\n".join(block) + "\n"
            found = re.search(r"^    permissions:\n((?:      .*\n)+)", text, re.M)
            return set(re.findall(r"^      ([a-z-]+): (\w+)$", found[1], re.M)) if found else set()

        asked = permissions(jobs_of("ci.yml")["same-tree"])
        self.assertEqual({("contents", "read"), ("checks", "read"), ("pull-requests", "read")}, asked)
        self.assertEqual(asked, permissions(jobs_of("release.yml")["ci"]))


if __name__ == "__main__":
    unittest.main()
