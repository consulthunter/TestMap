---
name: review-project
description: Compare TestMap's plans, docs, issues and pull requests with the code on v4, and report what is built, what isn't and what is out of date. Changes nothing until the user picks from the report. Use for "what's done and what's left", before a release, about once a month, or on one plan.
argument-hint: "[plan issue number or name; empty for everything]"
---

# Review the project

Two passes. The first only reads. The second changes what the user picked, and nothing else.

Read first: "Records" in [AGENTS.md](../../../AGENTS.md) and
["Plans and features"](../../../CONTRIBUTING.md#plans-and-features), which say when an issue closes. GitHub
commands are in [github.md](../../references/github.md).

## Pass 1: report

Run `git fetch origin` and note the commits of `origin/v4`, `origin/dev` and `origin/main`. Read the code and docs
as they are on `origin/v4` (`git show origin/v4:<path>`, `git grep <text> origin/v4`), not in a checkout that may
be behind.

**With one plan:** that plan, its sub-issues, and the bugs and pull requests about it. **Without:** every open
plan, one at a time, then the bugs, pull requests and docs that belong to none.

1. **Each sub-issue, open or closed.** Take its "Done when" and look for the thing itself on `origin/v4`: the
   command, the class, the column, the page. Name the file and the pull request.

   | Verdict | When |
   |---|---|
   | **built** | every part of "Done when" is on `v4` |
   | **partly** | some of it is; say which part isn't |
   | **not built** | you searched and it isn't there; say what you searched for |
   | **can't tell** | it depends on something you can't see, such as a run on the user's machine |

   A closed issue, a merged pull request that names it or a page that says so is where to look, not the proof. When
   in doubt it is "partly" or "can't tell": a wrong "built" closes the wrong issue.
2. **Each open bug:** not fixed, fixed on `v4` or `dev` and waiting for `main`, or on `main` and still open. A fix
   whose commit has no `Fixes #<n>` won't close by itself: list it.
3. **Open pull requests:** which names no feature, conflicts with another, or is finished and waiting for the user.
4. **Links:** a feature with no parent, a plan whose sub-issues are all closed.
5. **Is `dev` in `v4`?** `git log --oneline origin/v4..origin/dev` lists version 3 fixes that `v4` doesn't have yet.
6. **Plans in `Docs/design/`:** each status line against the code. Is what `left` names still open, and is
   anything open that it doesn't name?
7. **Docs:** the other pages in `Docs/`, `README.md` and `AGENTS.md`, and issue texts, that say something else than the code.

Write the report as [report.md](report.md) shows. Give every proposed change a number, with its exact effect, so
the user can answer "all", "1, 3 and 4" or "none". Then **stop**. No comment, label, issue or doc changes before
that answer.

## Pass 2: only what was picked

- Read each issue again just before you change it. If it is no longer as the report says, skip it and say so.
- A feature closes with a comment that names the pull request that built it. A bug is closed by hand only when its
  fix is on `main`.
- New issues follow [sub-issue.md](../create-plan/sub-issue.md), and bugs go through
  [file-bug](../file-bug/SKILL.md).
- Doc changes go together in one pull request into `v4`, from a `docs/<topic>` branch. Merging it is a question of
  its own.

End with what changed, with links, and what you skipped.
