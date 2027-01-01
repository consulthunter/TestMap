# How It Works

TestMap is a pipeline application. Each command builds a project context, prepares a workspace, runs
one or more analysis or generation steps, and persists results to a per-project SQLite database.

## 1. Repository Ingestion

TestMap reads targets from `RuntimeConfig.FilePaths.TargetFilePath`. Experiments require a pinned
YAML manifest that binds each `owner/repository` to a full commit SHA; discovery commands may still
read URL lists. For each repository, it creates a local project workspace under
`RuntimeConfig.FilePaths.TempDirPath` and an output/database area under
`RuntimeConfig.FilePaths.OutputDirPath`.

The workspace is treated as disposable experiment state. Generation and tool attempts are rolled back
between lanes and attempts so the next attempt starts from the pinned commit: a forced checkout and
hard reset to that commit, then removal of untracked files and `bin`/`obj` directories. The workspace
pins `core.autocrlf=false` and `core.eol=lf`, so files are checked out exactly as committed and an
agent container that rewrites a file with LF endings does not leave a phantom modification behind.

## 2. Project Discovery

The discovery steps locate solutions, C# projects, test projects, source files, and test files.
No setting names a test framework. MSBuild gives each project as it is after all its imported files, so packages
from a `Directory.Build.props` count too, and the compiler says what each attribute is. So TestMap finds the tests of
xUnit, NUnit, MSTest and TUnit, of packages that build on them, and of a project's own attributes.
When a project's packages can't be restored, it compares the names of the attributes and saves that it did.
[The rules](reference/rules.md#finding-tests) say it exactly.

After the repository's own tests have run, TestMap compares them with the tests it found. The table
`test_detection_differences` lists each one that ran and wasn't found, or was found and gave no result, with the reason.

Projects are loaded with the .NET SDK on the machine, also when they target an older .NET. If
`global.json` asks for an SDK that isn't installed, TestMap takes the `sdk` part out of the file while it
loads the projects, puts the file back, and writes a warning to the project's log with both versions.
The tests run in a container and follow the file as it is.

Before the first run, TestMap decides which system, SDK, target framework and command the tests get, and saves
each answer with its source and reason. It asks the project's GitHub Actions workflows first, then the project
files. The workflows are only read, never run. [The rules](reference/rules.md) are on one page, together with those that
choose methods and name results.

A project can have several target frameworks, with code that is only there for some of them. The repository's tests run
as one framework, and TestMap [reads the code](reference/rules.md#project-framework), mutates it and measures every
attempt for the same one.

If a solution can't be loaded, the repository stops with a message that names it. A file that isn't a
valid solution, such as test data, is skipped with a warning, unless the repository has no valid one.

## 3. Static Analysis

Roslyn analysis extracts source structure into a database model:

- files
- namespaces
- objects and types
- members and methods
- invocations
- source/test relationships
- access paths from tests to methods

This tells later generation steps how a test can legally reach a target method.

Calls in tests that check something are marked as assertions. Every test method gets a count of them and a label
for how strong they are together. [ASSERTIONS.md](ASSERTIONS.md) has the rules.

Members are versioned rather than overwritten. The baseline analysis writes `Baseline` rows. When an
attempt is analyzed, unchanged members reuse their baseline row, and members the attempt added or
changed get new rows tagged with the attempt (`ToolAttempt` with its id, or `LlmAttempt`). Baseline
evidence is never rewritten by an attempt.

Source/test mappings come from a Roslyn trace of each test method: it follows calls through test
helpers (up to `MaxTestCodeDepth`) and the setup of the test's class, and stops at the first production
member reached. [Links from tests to methods](components/measurements.md#links-from-tests-to-methods) says
what happens at a call through an interface. Each analysis
pass traces once, after every project has been analyzed. The baseline pass traces all tests; an
attempt pass traces only the tests that attempt added or changed. Calls resolve only to the member
versions that pass observed on disk. Mappings are updated in place by
`(source member, test member)`, so their ids stay stable and links to them
from the candidate inventory and from generated tests remain valid.

## 4. Evidence Collection

Depending on the command and project support, TestMap collects:

- build and test results
- coverage reports
- mutation testing reports
- code metrics
- test smells
- source/test mappings

The tests run in [an image of the repository's own](SETUP.md#an-image-for-each-repository). Everything on Windows uses the
shared validation image, and so does `generate-tests` for a repository without a test project.

What is collected is saved once it is complete, and nothing writes to it any more. Every experiment on the same commit works
on a copy, so it repeats none of this, and its attempts can't change what the next one starts from
([saved databases](SETUP.md#saved-databases)).

Coverage gaps and surviving or no-coverage mutants become evidence for target selection and prompt
construction.

## 5. Candidate Selection

Candidate methods are selected from stored analysis data. A method can be chosen when its tests leave a
[gap](CONFIG.md#gaps): lines that they don't run, or a mutant that they reach and don't notice. Strategies can focus on existing mapped
tests, low coverage, mutation weakness, or metric-driven improvement. Candidate selection is
intentionally data-driven so experiment rows can be traced back to the same method and evidence.
[The rules](reference/rules.md#choosing-methods) say which methods can be chosen, and in which order.

For experiments split across multiple invocations, candidate cohorts separate sampling from
execution. A `create` run performs a seeded random ordering of the methods that can be chosen,
then saves them as a file, each with its path and the compiler's id. A `reuse` run finds those methods in its own
database and stops if one doesn't fit. This keeps attempt ownership and reporting isolated per
run while ensuring every compared model receives the same methods in the same order.

An experiment series groups those execution runs and provides their default resume namespace.
Compatibility checks bind a list to its repository, commit, task, gaps, selection settings,
candidate limit, and coverage thresholds. Every experiment has such a list, and can go on only with
the same one.

## 6. Built-In LLM Generation Lane

The TestMap lane uses the configured provider and generation profile to produce tests. The recommended
path is Basic Extension:

1. Collect the method, its coverage gaps and undetected mutants, an example test, the access path, and the signatures of
   the constructors that a test may need.
2. Ask the model for one structured patch JSON.
3. Apply the patch deterministically to the existing test file.
4. Capture the modified file snapshot.
5. Run Roslyn validation, build/test validation, coverage, and mutation measurement.
6. Run repair attempts when configured. The prompt says what the last attempt ended in, and asks for one thing: an answer
   that can be added to the file, code that compiles, or a test that passes. With
   [`ShowScoresInRepairs`](reference/rules.md#repair) it asks for a stronger test after a pass without a gain, which
   `generate-tests` does by itself.

Each generation attempt stores the raw patch, repair patch, modified file path, modified file
contents, modified file hash, validation result, timing, token estimate, and result classification.

## 7. Agent Tool Lane

The agent tool lane writes a task card, prompt, and evidence summary, then runs an agent. Claude Code, Codex and
mini-swe-agent run [in a container of the repository's own image](SETUP.md#agents), without a folder of this machine, a key or
a network. Gemini, Aider, OpenHands and Copilot still have an image each, and change the checkout directly.

The prompt gives an agent the same constructor signatures as a model gets. They are facts from the compiler: for each
type of the repository that the method or its class takes, what can be called and with which parameters. Neither gets
advice on what to test or how to build an input.

TestMap collects, and puts the changed files into the checkout when the agent worked on a copy:

- `patch.diff`
- changed files
- git status before and after
- the logs, and [what the agent did](reference/database.md#attempts) where its log says it
- the [tokens](components/measurements.md#tokens)

Agent metadata paths such as `.testmap`, `.codex`, `.claude`, `.aider`, and `.gemini` are excluded
from changed-file counts.

## 8. Validation And Measurement

Before either lane runs, each candidate gets one targeted coverage and mutation baseline. Both lanes
compare against that same baseline, it is stored in `candidate_baselines`, and a resumed run reuses
it rather than measuring again. It stops when that baseline comes from
[another image, tool or setting](reference/rules.md#collection).

One function measures what either lane put into the workspace, and doesn't know which one it was: it
re-analyzes every project in dependency order, finds the tests that are new, builds the test project,
runs its tests with coverage and mutation testing, and compares them with the shared baseline. The
workspace is then rolled back to the pinned commit. `generate-tests` is measured the same way, against a
run of the method's own tests before its first attempt. When those can't be measured, it writes no test for the method.

The two sides are projects of their own. `TestMap.Generation` gets a task and gives back a patch, what it used and its log,
and knows neither the experiments nor the database. `TestMap.Experiments` chooses the methods, has the patches written,
and measures, sorts and saves them. Between attempts it tells the generator only what the rule
[repair](reference/rules.md#repair) lets it see.

The key distinction:

- The LLM lane applies one structured test patch per attempt.
- Agent tools can make broader repository changes, usually adding one or more tests.

Both lanes are evaluated through the same persisted evidence and result reporting path.
[The rules](reference/rules.md#results) say how a failure is sorted and what an attempt counts as.

## 9. Reporting

Experiment mode writes row-level results to CSV and persists richer data to SQLite. The CSV is for
analysis and comparison; the database is the source of detailed attempt, execution, mapping, and
artifact metadata.

Attempt-time mappings persist beside the baseline ones. Consumers that describe the repository's own
tests (prompt context selection, the MSR and training exports) keep only mappings whose test member
is a `Baseline` row. See `Analysis/docs/data_reference.md`.

## 10. Revision and Integrity Provenance

The manifest byte hash is the provenance root. Before SQLite initialization, TestMap validates the
origin, obtains the requested commit, checks it out detached, and verifies a clean tree. Requested
and resolved commits must be identical.

Workspace integrity is observed before extraction, baselines, experiment start, every attempt,
post-attempt analysis, after rollback, and before result publication. A moved `HEAD`, wrong origin,
invalid repository, unexpected dirty state, or failed restore blocks validation and positive-impact
classification. Cleanup always targets the persisted base commit, never whatever `HEAD` happens to
be after an agent exits.

Canonical result schema 3.0 repeats target and revision provenance on attempt, generated-test, and
test-result rows. Analysis uses `repository_family_key` for a project across revisions and
`repository_revision_key` for one exact commit.
