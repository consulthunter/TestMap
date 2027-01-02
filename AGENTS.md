# Agent Guide

TestMap is a C#/.NET 10 tool that mines C# repositories, persists a Roslyn model of their source and
tests to a per-project SQLite database, and evaluates LLM-generated tests and agentic coding tools
against coverage and mutation evidence. `Analysis/` is the Python package (with notebooks and R
models) that turns experiment outputs into datasets. Read `README.md` and `Docs/HOW_IT_WORKS.md` first,
and `Docs/components/measurements.md` before changing measurement code.

## Layout

```text
TestMap/                      application: the commands and their steps, Docker images
TestMap/Config/               experiment configs (eval-config.json is the full evaluation)
TestMap/Data/                 pinned YAML target manifests (evaluation.yaml, pilot.yaml, example.yaml)
TestMap.Core/                 code analysis, test runs, images, EF Core persistence, migrations
TestMap.Generation/           the generator: a task goes in, and a patch of a model or an agent comes out
TestMap.Experiments/          the harness: choosing, measuring, sorting, saving and reporting
TestMap.UnitTests/            unit tests (in-memory SQLite, in-memory Roslyn workspaces)
TestMap.IntegrationTests/     database layout, git materialization, real MSBuild workspace
TestMap.EndToEndTests/        command-level tests
Analysis/                     Python analysis package (uv), notebooks, R models, docs/data_reference.md
Replication/                  data and instructions for the published studies and pilots
Docs/design/                  plans and decisions, each with a status
```

## Commands

```powershell
dotnet build TestMap.slnx
dotnet test TestMap.UnitTests/TestMap.UnitTests.csproj
dotnet test TestMap.IntegrationTests/TestMap.IntegrationTests.csproj
dotnet run --project .\TestMap\TestMap.csproj -- experiment --config .\TestMap\Config\<config>.json

cd Analysis
uv sync
uv run pytest -q
```

Experiments need Docker Desktop (`desktop-linux` context) and the images in `Docs/SETUP.md`. Secrets
come from `TestMap/.env`; never print or commit its values. Launch long runs from a PowerShell
terminal, not from an IDE.

## Invariants

- **The generator knows nothing of the experiments or the database.** `TestMap.Experiments` uses `TestMap.Generation`, never
  the other way round, and a patch is judged the same whether a model or an agent wrote it. What a writer may see comes back
  to it as `PatchFeedback`. A unit test checks the borders of the projects.
- **A type is `(file, signature)`,** and a signature is the compiler's id. A name alone doesn't tell `Result` from `Result<T>`.
- **Baseline evidence is never rewritten by an attempt.** Members are versioned by
  `(object, signature, origin_kind, origin_attempt_id)`: unchanged members reuse the `Baseline` row,
  changed or new members get `ToolAttempt` / `LlmAttempt` rows. Fix entity identity rather than adding
  per-attempt snapshot tables.
- **Source/test mappings are traced once per analysis pass**, through
  `IAnalyzeProjectService.RefreshSourceTestMappingsAsync`, after every project is analyzed and before
  rollback. Rows are upserted by `(source, test)` so mapping ids stay stable.
  Readers that mean the repository's own tests filter to test members with `origin_kind = 'Baseline'`.
- **Both lanes compare against one targeted baseline per candidate** (`candidate_baselines`).
- **Workspaces are restored to the pinned commit** after every attempt; `core.autocrlf=false` and
  `core.eol=lf` are pinned so container rewrites do not leave phantom changes.
- **A schema change makes the migration `Version4Layout` anew** until a study uses version 4, and adds one after it from
  then on (`Docs/reference/database.md`). Ask before changing the layout; prefer a change that fits the existing one.
  A table needs something that writes it and something that reads it: add both to `Docs/reference/database.md`.
- **The exported tables stay the same when the layout changes.** A new table or column goes into `ExportedTables`, or into its
  list of what is left out. One that changes is made up for there, or `ExportedTables.Version` goes up and
  `Analysis/src/analysis/tables.py` learns the new version.
- **Version 4 refuses a database that version 3 or an earlier layout made**, and never changes it.
- **A decision that can change a result is a rule:** one function with a `[Rule]` attribute that describes it.
  `Docs/reference/rules.md` is written from these. After changing one, run the unit tests with `TESTMAP_UPDATE_DOCS=1`, and
  raise its group's number in `RuleVersions` when it decides differently.
- **A saved database is never written to,** and is used again as long as its key is the same
  ([Docs/SETUP.md](Docs/SETUP.md#saved-databases)). Whatever else can change what is collected has to be a part of
  `CollectionInputs`. When the code analysis finds something else, raise `RuleVersions.Analysis`: the end-to-end test
  `CodeAnalysis_FindsWhatItsVersionStandsFor` fails when it was forgotten.
- **Missing is empty and has a reason, never zero.** Zero means that TestMap looked and found nothing.
- **Every number says what it is about:** attempt, test, method, source project or repository. A project's
  mutation score stays the project's, also for a mutant inside the target method.
- **A changed meaning gets a new version name** (`coverage-integrity-v1`, `strength-1`), and rows with different
  names are never compared. The checklist is in
  [CONTRIBUTING.md](CONTRIBUTING.md#when-you-change-what-is-measured).
- **Failures are results.** An attempt that didn't compile, timed out or changed nothing keeps its row.
- **An attempt with several tests is measured as a whole.** No test gets a share of its coverage or mutation change.
- **The study design is frozen.** New agent or architecture ideas are future work, not changes to the
  running evaluation. Changes that could shift analysis results (Roslyn, MSBuild, Semantic Kernel,
  pandas) must be called out.

## Working Conventions

- Version 4 is built on `v4`: branch from it (`feature/<topic>`, `fix/<topic>`, `docs/<topic>`) and open the
  pull request into it. `dev` is version 3 and takes only fixes that a running study needs; `dev` is then
  merged into `v4`, never the other way round. `main` holds releases.
- The build check runs the unit tests on every pull request and must pass. Merging waits for the
  maintainer's yes to that pull request. Commit only when asked.
- Commit messages: `fix(scope): <present participle> ...`, for example
  `fix(mapping): tracing once per analysis pass and upserting mappings`.
- Experiments usually run on a separate machine. Before reviewing pilot data, confirm which build
  produced it (`__EFMigrationsHistory`, stack-trace paths, log formats).
- Code and comments follow the surrounding style; tests use xUnit with `[Trait("Category", ...)]`.

## Records

This repository is public, and so are its issues, pull requests and build logs. Leave out unpublished
results, folder paths from someone's machine, keys, and private endpoint details.

- **Open bugs are GitHub issues** with the `bug` label (the Bug report form). File one when you find a bug
  you are not fixing now. It stays open until the fix is on `main`: put `Fixes #<n>` in the fixing commit's
  message, and GitHub closes it when that commit reaches `main`.
- **Every feature belongs to a plan.** A plan with work left is a page in
  [Docs/design](Docs/design/README.md#live-plans) and an issue with the label `plan`, and each feature is a
  sub-issue of it (label `enhancement`, or `run` when it is a real run). Before you build one,
  find its issue, or add it under its plan. Name it in the pull request (`Feature: #<n>`).
- **A finished feature updates its docs in the same pull request:** the page in `Docs/` that describes what
  changed, `Analysis/docs/data_reference.md` when a column changes, and the plan's page with its status line.
- **A feature's issue closes when it is built on `v4`.** Closing keywords only work on `main`, so close it by
  hand after the merge, with the pull request in the comment ([how](CONTRIBUTING.md#plans-and-features)).

## Skills

The steps we repeat are skills in `.claude/skills/`; `/<name>` starts one. The rules stay on this page and in
[CONTRIBUTING.md](CONTRIBUTING.md): when a skill disagrees with them, they win, and the skill gets fixed.

| Skill | Use it |
|---|---|
| [create-plan](.claude/skills/create-plan/SKILL.md) | to plan a feature, study or refactor, and to open its issue and sub-issues once the plan is approved |
| [file-bug](.claude/skills/file-bug/SKILL.md) | for a bug you are not fixing now |
| [finish-feature](.claude/skills/finish-feature/SKILL.md) | when a feature's code works: docs, results it changes, the pull request, and its issue after the merge |
| [review-project](.claude/skills/review-project/SKILL.md) | to compare plans, docs, issues and pull requests with the code. Reports first, changes only what is picked |

None of them merges, or posts anything, without a yes.
