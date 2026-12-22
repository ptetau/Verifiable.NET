#!/usr/bin/env python3
"""Decides whether a push to main may skip the test and pack jobs of ci.yml (#422).

It may only when the pushed commit has the same git tree as the head of the pull request it was merged from, and every
check in REQUIRED_CHECKS passed on that head. Any doubt runs everything.

Writes skip=true|false (and, on a skip, pr= and tree=) to GITHUB_OUTPUT, and the reason to the job summary. Reads the
repository with `gh api` (contents, checks and pull-requests: read). No text written by a pull request's author is read.
Tests: python3 -m unittest discover -s scripts/ci
"""

import json
import os
import re
import subprocess
import sys
from typing import NamedTuple, Optional

SHARDS = ("main", "tv-a", "tv-b", "a-l", "m-z")

# Every job of ci.yml and quality.yml that runs on a pull request, by check name. This is the one list; the test
# test_the_required_checks_are_the_jobs_a_pull_request_runs fails when a job is added, renamed or removed.
# The unit tests of this script run in "pack", so a head on which they failed is not skipped.
REQUIRED_CHECKS = (
    # ci.yml
    *(f"{platform} ({shard})" for platform in ("linux", "windows", "macos") for shard in SHARDS),
    "windows (x86 native integers)",
    "verify-linux",
    "verify-windows",
    "verify-macos",
    "pack",
    # quality.yml (the advisory jobs too: a red one is a doubt)
    "guard (gate configuration needs a label)",
    "format",
    "selftest (every gate rejects its canary)",
    "vulnerable packages",
    "analyzers (count ratchet) + complexity",
    "semgrep (anti-gaming rules)",
    "devskim (security patterns)",
    "codescore (touched methods, before and after) + code map",
    "scaling (verifier cost growth)",
    "hotspots (advisory, never blocks)",
    "mutation (Stryker, diff-scoped)",
)

# 1000 check runs: a head with more is not one this script understands.
MAX_PAGES = 10


class ApiError(Exception):
    pass


class Decision(NamedTuple):
    skip: bool
    reason: str
    tree: Optional[str] = None
    pr: Optional[int] = None
    url: Optional[str] = None


def gh_api(path):
    try:
        done = subprocess.run(["gh", "api", path], capture_output=True, text=True, check=True, timeout=60)
        return json.loads(done.stdout)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        detail = getattr(error, "stderr", None) or str(error)
        raise ApiError(f"gh api {path}: {detail}") from error


def decide(env, api=gh_api):
    try:
        return _decide(env, api)
    except Exception as error:  # Fail safe: whatever went wrong, run everything.
        return Decision(False, f"could not decide: {type(error).__name__}: {error}")


def _decide(env, api):
    repo, sha = env["GITHUB_REPOSITORY"], env["GITHUB_SHA"]
    # A workflow called by another sees the caller's event, ref and workflow ref, so release.yml never gets past here.
    if not (
        env["GITHUB_EVENT_NAME"] == "push"
        and env["GITHUB_REF"] == "refs/heads/main"
        and env["GITHUB_WORKFLOW_REF"] == f"{repo}/.github/workflows/ci.yml@refs/heads/main"
    ):
        return Decision(False, "not a push to main that started ci.yml itself")

    commit = api(f"repos/{repo}/git/commits/{sha}")
    before = env["PUSH_BEFORE"]
    # One commit on top of the old tip: not a rebase of several commits, a push of several, or a force push.
    if commit["parents"][0]["sha"] != before:
        return Decision(False, "the push is not one commit on top of the previous main")

    pulls = api(f"repos/{repo}/commits/{sha}/pulls?per_page=100")
    if len(pulls) != 1:
        return Decision(False, f"no single pull request for this commit ({len(pulls)} found)")
    pull = pulls[0]
    number, head = int(pull["number"]), pull["head"]["sha"]
    if not (pull["merged_at"] and pull["merge_commit_sha"] == sha and pull["base"]["ref"] == "main"):
        return Decision(False, f"PR #{number} was not merged into main as this commit")
    if (pull["head"]["repo"] or {}).get("full_name") != repo:
        return Decision(False, f"PR #{number} comes from a fork")
    if not re.fullmatch("[0-9a-f]{40}", head):
        raise ValueError("the head of the pull request is not a commit id")
    if head == sha:
        return Decision(False, f"the head of PR #{number} was pushed directly, not merged")

    tree = commit["tree"]["sha"]
    if not re.fullmatch("[0-9a-f]{40}", tree):
        raise ValueError("the tree of the commit is not a tree id")
    if api(f"repos/{repo}/git/commits/{head}")["tree"]["sha"] != tree:
        return Decision(False, f"PR #{number} passed a different tree than {tree}")

    # CI on a pull request tests its head merged with main. Only when the previous main is already in the head is that
    # merge the head's own tree, the one compared above.
    if api(f"repos/{repo}/compare/{before}...{head}?per_page=1")["status"] != "ahead":
        return Decision(False, f"PR #{number} was not up to date with main, so its checks tested another tree")

    red = not_passed(api, repo, head)
    if red:
        return Decision(False, f"on PR #{number} these checks did not succeed: {', '.join(red)}")

    url = f"{env.get('GITHUB_SERVER_URL', 'https://github.com')}/{repo}/pull/{number}/checks"
    return Decision(True, f"skipped because tree {tree} passed in PR #{number}", tree, number, url)


def not_passed(api, repo, head):
    """The required checks whose latest run on head is missing or not a success."""
    runs = []
    for page in range(1, MAX_PAGES + 1):
        answer = api(f"repos/{repo}/commits/{head}/check-runs?filter=latest&per_page=100&page={page}")
        runs += answer["check_runs"]
        if len(runs) >= answer["total_count"] or not answer["check_runs"]:
            break
    if len(runs) != answer["total_count"]:
        raise ValueError(f"read {len(runs)} of {answer['total_count']} check runs")

    # filter=latest still lists one run per check suite, so a name can come twice: the newest run (highest id) decides.
    latest = {}
    for run in sorted(runs, key=lambda r: r["id"]):
        if run["app"]["slug"] == "github-actions":
            latest[run["name"]] = (run["status"], run["conclusion"])
    return [name for name in REQUIRED_CHECKS if latest.get(name) != ("completed", "success")]


def main():
    decision = decide(os.environ)
    reason = " ".join(decision.reason.split())
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        output.write(f"skip={'true' if decision.skip else 'false'}\n")
        if decision.skip:
            output.write(f"pr={decision.pr}\ntree={decision.tree}\n")
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
        if decision.skip:
            summary.write(f"## Tests and pack skipped\n\n{reason}: [the checks of PR #{decision.pr}]({decision.url})\n")
        else:
            summary.write(f"Running everything: {reason.replace('<', '&lt;')}\n")
    # A workflow command: %, CR and LF are escaped, and reason holds no newline.
    if decision.skip:
        print(f"::notice title=Tests and pack skipped::{reason}: {decision.url}".replace("%", "%25"))
    else:
        print(f"Running everything: {reason}".replace("::", ": :"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
