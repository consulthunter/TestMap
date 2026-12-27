---
name: create-plan
description: Write a plan for a piece of TestMap work and, once the user approves it, open its GitHub issue and sub-issues. Use when the user asks to plan a feature, a study or a refactor, or wants an approved plan put on GitHub. It never starts building.
argument-hint: "[what to plan]"
---

# Create a plan

Two passes with a stop between them: write the plan, then put the approved one on GitHub.

Read first: "Records" in [AGENTS.md](../../../AGENTS.md) and
["Plans and features"](../../../CONTRIBUTING.md#plans-and-features) in CONTRIBUTING.md. GitHub commands are in
[github.md](../../references/github.md).

## 1. Is it a new plan?

Look at the open `plan` issues and at `specs/`. When one already covers the work, propose sub-issues under it
instead of a second plan.

## 2. Write it

- **Read the code the plan touches,** on an up-to-date `origin/v4`, and note the commit. Every "today it does X"
  names a file, every number says whether it was measured or estimated, and what you didn't check is listed.
- **Follow [plan-issue.md](plan-issue.md).** What there will be comes first. Leave out a section with nothing in it.
- **Cut the work into steps of about one pull request,** in build order. Each has a "done when" that someone else
  could check. A step that needs Docker, a model or a particular machine is a run.
- **Decisions that are the user's stay open,** each with what you recommend and why.
- **Say what each step does to results:** nothing, new columns, or a changed meaning. A change in what is measured
  also needs a specification in `specs/` ([constitution](../../../.specify/memory/constitution.md)); make it the
  first step.

Show the user the plan and the text of every sub-issue as files outside the checkout. **Stop here.** Issues are
public, so open none before the user has seen the texts and said yes.

## 3. After the yes

1. Open the plan's issue, label `plan` and the version it is for (`v3` or `v4`).
2. Open one sub-issue for each step from [sub-issue.md](sub-issue.md): `[feature]` with label `enhancement`, or
   `[run]` with label `run`. Attach each to the plan before you open the next, so a stop halfway leaves nothing
   loose. After such a stop, list the plan's sub-issues first and open only what is missing.
3. An existing issue that belongs here is attached, not copied. It can have only one parent.

Read the list of sub-issues back from GitHub and compare it with the plan's steps. Then report the plan and its
issue. Building any step waits for the user.
