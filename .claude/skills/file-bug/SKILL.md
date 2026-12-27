---
name: file-bug
description: File a TestMap bug as a GitHub issue - look for duplicates, check it in the code, write it in the Bug report form's shape and link it to the plan that waits for it. Use when the user reports a bug to file, or when you find one you are not fixing now.
argument-hint: "[what went wrong]"
---

# File a bug

Read first: "Records" in [AGENTS.md](../../../AGENTS.md), and
["Bugs"](../../../CONTRIBUTING.md#bugs) and
["What may be public"](../../../CONTRIBUTING.md#what-may-be-public) in CONTRIBUTING.md. GitHub commands are in
[github.md](../../references/github.md).

## 1. Is it known?

- Search issues, **open and closed**, with at least three different words: the step or command, the tool, the
  error's own text, the class. Read the ones that come close, and the open pull requests that touch the code.
- `git grep` `Docs/`, its plans in `Docs/design/` included. It may already be named as a known limit.
- **The same bug, open:** offer to add only what is new as a comment. **The same bug, closed:** check whether its
  fix is in the version that failed. If it is, file a new issue that names the old one.

## 2. Is it true, and still there?

Find the code on the branch it is about (`origin/v4`, or `origin/dev` for version 3) and read it. Say which commit
you read. Reproduce it when that is cheap and safe. If you can't, the issue says so: "seen once", or "read in the
code, not run". Keep what was seen apart from what you think causes it.

**A run's checkout can be ahead of GitHub.** Ask which commit it is on before you call the code the same.

## 3. Write it

Title: `[bug] <step>: <what goes wrong>`. The body has the sections of the
[Bug report form](../../../.github/ISSUE_TEMPLATE/bug_report.yml), as `###` headings with the form's own labels,
since the form isn't applied to an issue opened from the command line. Leave out a section that can't apply. For
one that does and that you can't fill, write "unknown", not a guess. Then:

- **Does it change recorded results?** Wrong or missing rows come first: say which, and how to tell them apart.
  Name columns and outcomes, never the numbers of an unpublished study.
- **Until then:** a way around it, if there is one.

## 4. File it

- Issues are public. Show the user the whole text and wait for their yes, unless their own message asked to file
  this bug and the text holds nothing they haven't said or that isn't in the public code.
- Labels `bug`, and `v3`, `v4` or both. Make it a sub-issue only when a plan can't go on without the fix.
- **It stays open until the fix is on `main`.** Whoever fixes it puts `Fixes #<n>` in the commit's message.

End with the link, what you searched, and what is still unknown.
