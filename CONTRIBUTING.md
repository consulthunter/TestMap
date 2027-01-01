# Contributing to TestMap

TestMap is a research tool: what it records is evidence for a study. Changes are judged first by whether they
keep those records correct, reproducible and honest. Read [AGENTS.md](AGENTS.md) for the invariants every
change keeps, and [Measurements](Docs/components/measurements.md) before you touch measurement code.

## Setup

[Docs/SETUP.md](Docs/SETUP.md) has the dependencies. Building also needs the GitHub Packages feed in
`nuget.config`, with a token that has `read:packages` in your own user-level NuGet configuration. Secrets go
only in `TestMap/.env`, which git ignores.

## Branches and pull requests

| Branch | What goes in |
|---|---|
| `main` | releases only |
| `dev` | version 3: only fixes that a running study needs |
| `v4` | version 4, from `feature/<topic>`, `fix/<topic>` and `docs/<topic>` branches |

- Open the pull request **into `v4`**, as a draft until it is ready. Say what a reader would see before and
  after, then how. Say what was not run for real, since much of the code drives Docker and models and can't run
  in the build check.
- A fix that version 3 needs goes into `dev` first, and `dev` is then merged into `v4`. Nothing goes from `v4`
  back to `dev`. Results from the two versions are never mixed in one study.
- **Never switch the branch of a checkout that is running an experiment.** Use a second clone.
- Commits: `fix(scope): ...`, `feat(scope): ...`, `docs(scope): ...`, one change per commit where practical.
- The build check (`.github/workflows/dotnet.yml`) builds the solution and runs the unit tests on every pull
  request. Read the number of tests in its log when you change how it runs.

## Before you push

```powershell
dotnet build TestMap.slnx
dotnet test TestMap.UnitTests/TestMap.UnitTests.csproj
dotnet test TestMap.IntegrationTests/TestMap.IntegrationTests.csproj   # when you touch the database, git or MSBuild
python3 -m unittest discover -s TestMap/Docker/runner                  # when you touch run.py

cd Analysis
uv run pytest -q                                                       # when you touch Analysis or a result column
```

## When you change what is measured

That is any change that can alter a number, who counts, or what an empty cell means. Answer these in the plan, or
in the pull request when it is small:

- **Purpose:** which question does the number answer?
- **Unit:** an attempt, a test, a method, a source project or a repository?
- **Who counts,** and who is left out, and where that is written down?
- **Compared with what?** Same target, same commit, same scope on both sides?
- **What does missing mean,** and where is the reason?
- **Where is it recorded:** table, column, result file, and the version name of the rule?
- **LLM against agents:** does it mean the same in both lanes?
- **Old results:** do they still compare? If not, the rule gets a new version name.

It needs a test for the rule itself, and one where it crosses into the database, the result file or `Analysis`.
Then update [Measurements](Docs/components/measurements.md) and the
[data reference](Analysis/docs/data_reference.md). Before a pilot, run the whole thing once on a few small
repositories and look at the database, the result files and the notebooks together.

**After a change of the database's layout,** run one small experiment before and after it, with a stand-in for the model
that costs nothing, and compare the results: `scripts/compare_layouts.py` says how. It needs Docker.

## The documentation

| Part | Where |
|---|---|
| How to use TestMap | `README.md` and `Docs/`, by hand |
| The rules | [`Docs/reference/rules.md`](Docs/reference/rules.md), written from the code. A unit test fails when it is out of date, and `TESTMAP_UPDATE_DOCS=1` writes it again |
| The exported tables | [`Docs/reference/tables.md`](Docs/reference/tables.md), written from the code in the same way |
| Plans and decisions | [`Docs/design/`](Docs/design/README.md), each page with a status line |
| Columns of the datasets | [`Analysis/docs/data_reference.md`](Analysis/docs/data_reference.md) |

`README.md`, this page and `Docs/`, without the design docs, are also a site, built with
[Zensical](https://zensical.org) (`zensical.toml`). It isn't published yet. To see it you need only
[uv](https://docs.astral.sh/uv/):

```powershell
uv run scripts/docs.py serve   # preview at http://localhost:8000, reloads when a page changes
uv run scripts/docs.py build   # strict build into site/, then a check of every link
```

Run `build` when you change a page. Write links the way GitHub needs them, relative to the file; on the site they
lead to the right page, and links to anything that is no page go to GitHub. A new page needs a line under `nav` in
`zensical.toml`.

## What may be public

Issues, pull requests, commits and build logs are public. Leave out:

- results of a study that isn't published, and numbers someone could work them out from
- folder paths from someone's machine, and user names in them
- keys, tokens, `.env`, and addresses of private endpoints
- log lines you haven't read

## Plans and features

What is planned is on GitHub as issues:

| Issue | Label | Closes when |
|---|---|---|
| **Plan:** what will be there and why, with a sub-issue for each step | `plan` | every sub-issue is closed |
| **Feature:** a sub-issue of its plan, about one pull request in size | `enhancement` | it is built on `v4` |
| **Run:** a sub-issue that needs Docker, a model or a particular machine | `run` | its result is written up |
| **Bug:** a sub-issue when a plan waits for it, otherwise on its own | `bug` | the fix is on `main` |

`v3` and `v4` say which version an issue is about. `watch` is for issues that come from a watched run.

- **The plan's page has the reasons, and its issue has the steps.** The page is `Docs/design/plan-<topic>.md`, with a
  row in [the list of plans](Docs/design/README.md#live-plans). One page for a plan, none for a single feature.
- **Start** from the feature's issue. When there is none, open one and add it with **Add sub-issue** on the
  plan's issue.
- **The pull request** names the feature (`Feature: #<n>`) and updates the docs with the code.
- **After the merge into `v4`**, close the feature by hand. GitHub's closing keywords act only on `main`, so
  `Closes #<n>` in a pull request into `v4` does nothing:

  ```powershell
  gh issue close <n> --comment "Built on v4 in #<pull request>"
  ```

- A small step doesn't need an issue: make it a checklist line in the feature's issue.

## Bugs

- Report a bug with the **Bug report** form. Say whether it changes recorded results: wrong or missing rows
  come before everything else.
- It stays open until the fix is on `main`. Put `Fixes #<n>` in the fixing commit's message, not only in the
  pull request, and GitHub closes the issue when the commit reaches `main`.
- The smallest reproduction is one target and one candidate (`CandidateLimit` 1) with its own output, log and
  temp folders, so no study's records are touched.
