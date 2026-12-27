---
name: finish-feature
description: Take a TestMap feature from "the code works" to closed - check it against its issue, update the docs, say what it does to results, write the pull request, and close the sub-issue after the merge into v4. Use when a feature's code is ready, when a pull request needs its docs and description, or right after one is merged.
argument-hint: "[pull request or issue number]"
---

# Finish a feature

Read first: "Records" in [AGENTS.md](../../../AGENTS.md) and
["Plans and features"](../../../CONTRIBUTING.md#plans-and-features). GitHub commands are in
[github.md](../../references/github.md). If the pull request is already merged into `v4`, start at step 5, but do
steps 1 and 2 as checks first.

## 1. Does it do what its issue says?

Find the issue (`Feature: #<n>` in the pull request, else search the plan's sub-issues). Hold the diff against its
checklist and "Done when", line by line. No issue: draft one from
[sub-issue.md](../create-plan/sub-issue.md) under the plan that fits, and ask before opening it.

When part of it is missing, tell the user which part. They choose: finish it, or move the rest to a sub-issue of
its own. Until then the issue stays open after the merge.

## 2. Docs, in the same pull request

- [ ] The page in `Docs/` that describes what changed. `git grep` the old command, setting or sentence in `Docs/`,
      `README.md` and `Analysis/`
- [ ] A setting changed: `Docs/CONFIG.md`, and the example configs in `TestMap/Config/`
- [ ] A result column changed: `Analysis/docs/data_reference.md`, and the schema version
- [ ] What a number means, who counts or what an empty cell says changed: `Docs/components/measurements.md`, and the
      [checklist](../../../CONTRIBUTING.md#when-you-change-what-is-measured)
- [ ] The plan's page in `Docs/design/`: its status line (date, commit, what is left), and the step itself when it
      turned out differently. A plan with nothing left moves to `Docs/design/archive/`, and its row with it
- [ ] The plan's issue, when a step turned out differently: propose the new text

Write what is there now, not what was done. Say "not run for real" where that is so.

## 3. What it does to results

Say one of these in the pull request, with the reason:

- **Nothing:** the same input gives the same rows.
- **More:** new columns or rows; old ones keep their meaning.
- **Different:** the same input gives other values. Name the columns, whether old and new results can be compared,
  and the version that tells them apart.

Then what the user has to do: migrate a database, rebuild an image, mine a repository again.

## 4. The pull request

Into `v4`, with the description from [pull-request.md](pull-request.md). Run the checks in
["Before you push"](../../../CONTRIBUTING.md#before-you-push), and write down any you couldn't. Compare its files
with those of the other open pull requests and name each overlap, since the second to merge has the conflict.
Check the text against ["What may be public"](../../../CONTRIBUTING.md#what-may-be-public).

When the build check is green, ask the user whether to merge it. **Never merge without that yes.**

## 5. After the merge into `v4`

1. Check that the merge is on `origin/v4`. A pull request merged into another branch doesn't count.
2. Close the feature's issue with the comment "Built on v4 in #<pull request>", and add what still waits for a real
   run. A `[run]` issue closes when its result is written up.
3. Leave it open, and say what is missing, when step 1 found a gap or a box in its checklist isn't done.
4. **Bugs stay open** until the fix is on `main`. Check that a commit's message says `Fixes #<n>`; if none does,
   tell the user that the bug won't close by itself.
5. Was it the plan's last open sub-issue? Propose to close the plan's issue, and do it on their yes.

End with the issue's state, what changes in results, and anything the user's machine has to do next.
