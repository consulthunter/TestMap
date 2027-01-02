# Configuration

TestMap uses one JSON config file. The generated default lives at
`TestMap/Config/default-config.json`.

The top-level sections are:

- `RuntimeConfig`
- `TestingConfig`
- `AiProviderConfig`
- `ExperimentConfig`

Enum values can be written as kebab-case, PascalCase, or close aliases accepted by the friendly enum
converter. The generated files use kebab-case.

## RuntimeConfig

`RuntimeConfig` controls local paths, Docker image names, and run-level behavior.

Important fields:

- `FilePaths.TargetFilePath`: text file containing repository URLs.
- `FilePaths.LogsDirPath`: root for local logs. All project runs use the fixed UTC relative layout
  described below.
- `FilePaths.TempDirPath`: cloned repositories and temporary work.
- `FilePaths.OutputDirPath`: databases, experiment CSVs, and run artifacts. Give each study its own: it starts from what
  is already collected ([saved databases](SETUP.md#saved-databases)).
- `FilePaths.DatabasesDirPath`: where the saved databases of this machine go. Empty means the folder `databases` beside
  `images.yaml`, which is beside the target file.
- `Project.KeepProjectFiles`: when `false`, `collect-tests` removes each successfully prepared
  cloned workspace from `TempDirPath` after processing; when `true`, the workspace remains available
  for reuse and inspection. Pre-materialization failures are not allowed to delete an unverified or
  busy workspace.
- `Docker.DefaultContext`: Docker context used for Linux containers.
- `Docker.Images.ValidationSdkAll`: image used for build/test/coverage validation. Version 4's images
  are named `testmap4/...`; a config from version 3 names other images and has to be changed.
- `Docker.Images.AgentTools`: the image of each agent. `testmap4/agents:latest` has Claude Code, Codex and mini-swe-agent,
  which [run in the repository's own image](SETUP.md#agents). The others have an image each.
- `Docker.StrykerConcurrency`: parallel Stryker test sessions (default `3`). Only one repository runs Stryker at a time,
  so it no longer multiplies with `MaxConcurrency`. `0` passes no flag, so Stryker uses its own default of half the CPUs
  the container sees.
- `Docker.Machine`: how the processors and the memory of Docker are divided. Leave it out, and TestMap works it out from
  what Docker has. The rule is [machine](reference/rules.md#machine), and [Side by side](SETUP.md#side-by-side) has examples.
  - `KeepProcessors` and `KeepMemoryGb`: for TestMap and Docker themselves. Left out: one processor of up to four,
    otherwise two, and an eighth of the memory.
  - `AgentProcessors`: for all agents together. Left out: a third of the rest. `0` makes an agent count as a build, so that
    mutation testing waits for it.
  - `ProcessorsPerAgent` (default `2`) and `ProcessorsPerBuild` (default `4`): for each one. They decide how many run at once.

  Repositories are collected again after a change that gives mutation testing or a build other limits.
- `Docker.Limits`: after how many minutes a command in a validation container is ended, together with everything it
  started. `BuildMinutes` (default `60`) is for a build and for merging coverage, `TestMinutes` (default `60`) for one
  `dotnet test`, and `MutationMinutes` (default `720`) for one run of Stryker, which writes its report last and so has no
  score when it is ended. Each command has the whole time for itself. The rule is
  [time-limit](reference/rules.md#time-limit).
- `Docker.RepositoryImages.SizeLimitGb`: how much [saved images](SETUP.md#saved-images) may take in all (default `100`).
  It counts every image of a repository in this Docker, whichever target file it was made for. Beyond it, a new image is
  used and then removed; one that was there before stays. `0` means no limit. Layers that images share count for each of
  them.
- `Docker.RepositoryImages.RebuildChanged`: whether a new image may be built when one of the same commit was saved with
  another recipe (default `false`). A new Stryker or coverage tool needs no new image.
- `MaxConcurrency`: how many repositories go on at once. Their builds, agents and mutation testing
  [take turns](SETUP.md#side-by-side), so a high number costs memory of TestMap and no accuracy.

Measured runs should set `FilePaths.TargetFilePath` to a pinned YAML target manifest. A schema-3
manifest created with `targets create --url` contains one repository and links a content-addressed
resolution record. Configuration loading verifies that record's hash, requested URL, repository,
target identity, and exact commit without contacting GitHub again. Plain URL lists remain available
only to discovery workflows.

### Log Paths

Both pinned-manifest and legacy repository-list workflows allocate one directory per project run:

```text
<LogsDirPath>/YYYY-MM-DD/HH-mm-ss_<owner>-<repository>/
```

Both date and time come from one captured UTC run-start instant. `RunDateFormat` may change the
display or persisted run-date value, but it does not change this filesystem hierarchy. If the same
repository starts more than once in one second, later directories use deterministic `-02`, `-03`,
and subsequent suffixes. Every selected directory retains `.testmap-log-reservation`; existing or
partial directories are never reused or overwritten.

The primary project log is `<project-id>.log` for legacy runs and `run.log` for pinned runs. Child
Docker/test logs are written beside it. Pinned workspace, database, and artifact locations remain
scoped by immutable revision; the exact commit is retained in the manifest, materialized-revision
record, database, and target-execution report rather than encoded into the log directory.

```text
<TempDirPath>/<owner>/<repository>/<resolved-commit>/
<OutputDirPath>/<owner>/<repository>/<resolved-commit>/analysis.db
<OutputDirPath>/<owner>/<repository>/<resolved-commit>/artifacts/
<OutputDirPath>/project-validation.csv
```

`project-validation.csv` is the aggregate validation file for the configured target list. It is
not stored under any individual repository or commit directory. `collect-tests` replaces this file
at the start of an invocation so rows from different target-list runs are not mixed. When another run
still adds to it, the file stays, and both runs add their rows. Its last column,
`Environment`, says which system, SDK, framework and command the tests got, each with its source
([rules](reference/rules.md#environment)).

## TestingConfig.GenerationConfig

`TestingConfig.GenerationConfig` is the regular LLM generation profile. It is used directly by
`generate-tests`, and experiment mode also uses parts of it as the baseline generation profile.

Recommended Basic Extension defaults:

```json
{
  "Executor": "basic-extension",
  "BudgetMode": "pass-at1-repair-at5",
  "ContextMode": "chained-history",
  "Steps": {
    "EnableRoslynValidation": true,
    "EnableSpeculativePlanning": false,
    "EnableFinalTest": true
  }
}
```

The structured Basic Extension path asks the model for one patch-like JSON object, applies it
deterministically, validates it, and asks for another attempt when it failed.

`ShowScoresInRepairs` says [what a repair is told](reference/rules.md#repair). With `false` it sees only what the build and the
tests said, and the chain ends with the first attempt that passes. With `true` it also sees coverage and the mutation score, and
goes on until one of them gets better. Left out, it is `false` for `experiment` and `true` for `generate-tests`. An experiment
can't go on under another value than it started with.

### Which Tests `generate-tests` Keeps

`Acceptance` says what a generated test has to show before `generate-tests` commits it to the branch of the run
([the rule](reference/rules.md#acceptance)). By default it has to compile, run and pass, and either coverage or the mutation
score has to get better. `RequireCoverageImprovement` changes the last part: `true` wants coverage itself to get better, so a
test that only kills mutants is thrown away, and `false` keeps any test that passes. Configs from before `outcome-3` often
have it as `true`. Remove it to keep both kinds.

### Experimental Step Flags

These decomposed planning steps are useful for ablations, but should usually stay disabled for the
recommended Basic Extension one-shot path:

- `EnableSpeculativePlanning`
- `EnableScenario`
- `EnableMethodName`
- `EnableArrangePlan`
- `EnableInputPlan`
- `EnableActionPlan`
- `EnableAssertionPlan`

They can be enabled when intentionally studying multi-step prompting, but they may turn early model
assumptions into downstream constraints.

### Assertions a project wrote itself

TestMap knows the assertions of xUnit, NUnit, MSTest, FluentAssertions, AwesomeAssertions and Shouldly, the mock
checks of Moq, NSubstitute and FakeItEasy, and a few snapshot libraries. An assertion that a repository wrote
itself counts, but its kind is `unknown`. `TestingConfig.ProjectAssertions` tells what it checks:

```json
{
  "TestingConfig": {
    "ProjectAssertions": {
      "owner/repository": {
        "BeSuccess()": "boolean",
        "BeSuccess(value)": "value",
        "ShouldBePaid": "boolean"
      }
    }
  }
}
```

- An entry with parentheses matches only calls with as many arguments, and wins over one without.
- A listed method also counts when nothing else shows that it is an assertion.
- The kinds are `existence`, `boolean`, `value`, `error`, `containment`, `type`, `mock` and `snapshot`.
  [ASSERTIONS.md](ASSERTIONS.md) says what each means.
- A mistake in an entry stops the run before it starts.

## AiProviderConfig

Provider configs define model, endpoint, and credential defaults.

Common environment fallbacks:

- `OpenAi.ApiKey`: `OPENAI_API_KEY`
- `CustomOpenAi.ApiKey`: `CUSTOM_API_KEY`
- `Anthropic.ApiKey`: `ANTHROPIC_API_KEY`, `ANTHROPIC_KEY`
- `GoogleGemini.ApiKey`: `GEMINI_API_KEY`, `GOOGLE_GEMINI_API_KEY`, `GOOGLE_API_KEY`
- `GoogleCloud.ApiKey`: `GOOGLE_CLOUD_API_KEY`
- `GoogleCloud.AccessToken`: `GOOGLE_CLOUD_ACCESS_TOKEN`
- `GoogleCloud.TokenPath`: `GOOGLE_APPLICATION_CREDENTIALS`

Config values win over environment values. If the JSON field is non-empty, TestMap keeps it.

## ExperimentConfig

`ExperimentConfig` controls experiment-mode matrix construction and evaluation lanes.

Core fields:

- `Task`: what models and agents are asked to do, by [name](#tasks). The default is `add-tests`.
- `CandidateSelectionStrategy`: how candidate methods are ordered: `existing` (as they are read from the database) or
  `metric-driven-improvement`. `risk-weighted` was removed in version 4, and a config that names it stops
  with a message.
- `Approaches`: generation approaches to compare.
- `MetricsPaths`: evidence modes, such as `coverage`, `mutation`, or `coverage-and-mutation`.
- `BudgetModes`: `pass-at1`, `pass-at5`, or `pass-at1-repair-at5`.
- `ContextModes`: conversation history modes.
- `CandidateLimit`: number of candidate methods. With numbers in `CandidateGaps` it is their sum, whatever it says.
- `CandidateGaps`: [which gaps a method needs, and how many methods to take of each group](#gaps).
- `CandidateSmells`: [which test smells to remove](#removing-a-test-smell), for the task `remove-smell`.
- `MinCoverageThreshold` and `MaxCoverageThreshold` (0 and 0.99): the line coverage that counts as a coverage gap. They
  don't limit mutation gaps.
- `ExperimentSeriesId`: groups separately invoked runs into one logical experiment and becomes the
  default resume group when `Resume.ResumeRunId` is not set.
- `Resume`: re-running a configuration skips matrix items already `Completed` in the same resume
  group. `ResumeRunId` names the group explicitly; a run with no `ExperimentSeriesId` used its
  `experiment_runs.id` (usually `"1"`), so set `ResumeRunId` to that value to resume it.
  An item that an interrupted run had started begins again, also right after the interruption.
  `RetryFailed` (default `true`) re-executes items that ended `Failed`; set it to `false` to keep
  recorded failures (timeouts, crashes) as outcomes and run only the remaining work.
  A resumed run keeps the candidates its group's first run chose, in the same order, instead of
  selecting again. They are in the experiment's [list](#candidate-cohorts-and-chained-runs), with the settings that they
  were chosen with. The run stops and names each difference when the config now has other ones: the task, the gaps, the
  numbers, the limit, the seed, the coverage thresholds or the strategy. It also stops when the file is gone or changed.
  Prompts are rebuilt from
  the repository baseline the first run started from, never from evidence recorded by attempts.
  A run whose image, tools, `StrykerConcurrency`, share of the machine or rules differ from the ones its group was measured
  with [stops before its first attempt](SETUP.md#experiments-from-a-saved-image). So does one with another `Task`, or
  with a TestMap in which that task has changed.
- `CandidateCohort`: saves the chosen methods as a list in a file, or uses such a list.
- `OutputPath`: CSV path or output directory. While a repository runs, its rows are in a folder of its own beside the
  results file, `<results file>.parts`. They are added to the results file when it has ended, so several runs can share
  one. What a stopped run left there is added by the next experiment that ends.
- `Evaluation.TestMap.Enabled`: built-in LLM lane.
- `Evaluation.Tools.Enabled`: Docker agent-tool lanes.
- `Tools`: per-tool configuration.

Experiment mode uses `ExperimentConfig` for matrix dimensions, provider inclusion, candidate limit,
tool selection, and output. It uses `TestingConfig.GenerationConfig` for the generation profile
details that are not matrix dimensions, including step toggles, executor behavior, target-selection
defaults, and acceptance policy.

### Tasks

`ExperimentConfig.Task` and `TestingConfig.GenerationConfig.Task` say what to do. An experiment uses the first one, and
`generate-tests` the second. A run has one task.

| Task | Works on | In |
|---|---|---|
| `add-tests` | a method that its tests don't check completely | experiments, `generate-tests` |
| `remove-smell` | a test with a [test smell](components/measurements.md#test-smells) | experiments |
| `reduce-tests` | a group of tests, of which some add [nothing to the others](components/measurements.md#redundant-tests) | experiments |

The [page of rules](reference/rules.md#tasks) says what each one can choose, what an attempt may change, and when it
succeeded. A config can't change any of that. To compare other rules, make another task: write a class in
`TestMap.Experiments/Tasks` and add it to `TaskCatalog.BuiltIn`.

TestMap stops before it runs anything, and says what to change, when

- it doesn't know the task,
- `generate-tests` gets a task that is only for experiments,
- the config names a setting for choosing that the task doesn't use. A setting that isn't in the config is no problem.

Version 3 had the setting `Objective`, with the one value `test-suite-expansion`, which is now the task `add-tests`.
TestMap doesn't read `Objective` any more.

### Removing a test smell

```json
{
  "ExperimentConfig": {
    "Task": "remove-smell",
    "CandidateSmells": ["conditional-test", "sleepy-test"],
    "Approaches": ["naive"],
    "CandidateLimit": 20
  }
}
```

- `CandidateSmells`: which smells a test is chosen for, by the names in [this table](components/measurements.md#test-smells).
  **There is no default.** Count the smells in your repositories first, look at some tests by hand, and then choose the ones
  that are worth removing.
- `Approaches` has to be `naive`, since the prompt has no coverage gaps and no mutants to offer.
- `CandidateLimit` counts tests. `CandidateCohort` works as for methods.
- A model's answer takes the place of the test and may add helper methods and further tests. The rest of the file stays as
  it is. An agent can change anything, and is told not to.
- An attempt succeeds when [seven conditions](reference/rules.md#smell-outcome) hold and every test passes. Each is saved by
  itself in the table `attempt_checks`. The result files have all of them in `task_checks`, such as
  `smell-gone=yes;no-new-smell=yes;tests-kept=yes;assertions-kept=yes;only-test-class=yes;lines-kept=yes;mutants-kept=no`.
- With `ShowScoresInRepairs` true, a repair is also told which of them don't hold. Without it, a chain ends with the first
  attempt whose tests pass.
- `coverage_delta` and `mutation_score_delta` are there as for every task. A good attempt leaves them at 0, so the columns
  from `validated_success` on say nothing about this task: use `task_succeeded`.

### Making groups of tests smaller

```json
{
  "ExperimentConfig": {
    "Task": "reduce-tests",
    "Approaches": ["naive", "deletion"],
    "CandidateLimit": 20
  }
}
```

- The task needs no setting of its own. [`testmap redundant-tests`](components/measurements.md#redundant-tests) shows beforehand
  which tests of a repository can go. Those, and the tests that take their place, [make up the
  groups](reference/rules.md#test-group), and `CandidateLimit` counts groups.
- `Approaches`: `naive` asks a model. `deletion` asks nobody: it takes out the tests that can go and keeps the others as they
  are. It runs once for each group, whatever arms, budgets and context modes the config has, and is what the models and agents
  are to be compared with. In the results its `provider` is `None` and its `model` is `deletion`. A config with `deletion` alone
  needs no model.
- A model's answer takes the place of the whole group, as one test or several, and may add helper methods. The rest of the file
  stays as it is. An agent can change anything, and is told not to.
- An attempt succeeds when [five conditions](reference/rules.md#group-outcome) hold and every test passes. They are saved as for
  [smells](#removing-a-test-smell), and three numbers beside them that decide nothing, such as
  `group-smaller=yes;other-tests-kept=yes;test-cases=3->3;running-time-ms=12->9;test-file-lines=40->31;only-test-class=yes;lines-kept=yes;mutants-kept=yes`.
  Three tests that become one with three cases are fewer methods and not fewer cases, so look at both.
- `generated_test_method_name` and the columns about that test are those of the first test in the answer. `attempt_tests` has all
  of them.
- Use `task_succeeded`, as for smells. Without a saved image of the repository nobody knows which tests are flaky, and the log
  says so.

### Gaps

A method is worth another test when its own tests leave something open. That can be lines that no test ran, a **coverage
gap**, or a mutant that a test reached and none noticed, a **mutation gap**. The second kind also exists where every line
is covered. [The rule](reference/rules.md#gap) has the details.

```json
{
  "ExperimentConfig": {
    "CandidateGaps": {
      "Kinds": "both",
      "CoverageMethods": 10,
      "MutationMethods": 10
    }
  }
}
```

- `Kinds`: `both` (the default), `coverage` or `mutation`. With one kind, every method that has it can be chosen, also one
  that has both, and there is one group. `coverage` chooses the way TestMap did before version `selection-6` of the rules.
- `CoverageMethods` and `MutationMethods`: how many methods to take of each group. **A method with both gaps counts once, in
  the coverage group.** The mutation group has the methods with only a mutation gap. A group that has fewer isn't filled up
  with methods of the other one, and the log says how many are missing.
- **A study should set both of these numbers.** Without them, `CandidateLimit` methods are drawn from all together, and coverage gaps
  can crowd out the methods with only a mutation gap. The log says how many of each were chosen.
- `UntestedMethods`: how many methods to take that **no test reaches yet**. Without it an experiment takes none. They are a
  [group of their own](reference/rules.md#untested-method), and `Kinds` doesn't limit it. With only this number, an
  experiment is about nothing else. The first test goes into the class that tests other methods of the same type, or
  [into a new file](reference/rules.md#first-test), and the prompt says that the method has no test. Never average this
  group with the others: a first test gains more easily than one that adds to others.
- The seed is `CandidateCohort.RandomSeed`. The same commit and seed give the same methods in each group, and a larger
  number keeps the ones that a smaller one chose.

`generate-tests` has the same settings in `TestingConfig.GenerationConfig.TargetSelection`: `CandidateGaps`, `RandomSeed`
and `CandidateLimit`. It takes the coverage thresholds from `ExperimentConfig`.

The database and the result files say for each method which gaps it had and in which group it counted, so results can be
split by either.

### Candidate Cohorts And Chained Runs

**Every experiment saves what it works on as a list in a file,** also when the config doesn't ask for it. Without a name in
the config, the list is called like the run, such as `candidate-lists/Experiment_20270105_140000`.

Use a saved list of methods, a candidate cohort, when an experiment must be executed in separate CLI invocations, such as
when only one custom model can be hosted at a time.

First run:

```json
{
  "ExperimentSeriesId": "custom-model-study-2026-07",
  "CandidateLimit": 10,
  "CandidateCohort": {
    "Id": "custom-model-study-cohort-a",
    "Mode": "create",
    "Randomize": true
  }
}
```

`create` selects eligible candidates, randomly orders them after context and eligibility checks,
takes `CandidateLimit`, and saves them as a file. When `RandomSeed` is omitted, TestMap uses the same
fixed seed each time, so the same commit gives the same methods. Set another `RandomSeed` for another sample.

Later runs:

```json
{
  "ExperimentSeriesId": "custom-model-study-2026-07",
  "CandidateLimit": 10,
  "CandidateCohort": {
    "Id": "custom-model-study-cohort-a",
    "Mode": "reuse"
  }
}
```

`reuse` takes the methods of the list, in its order. Do not specify `RandomSeed` in reuse mode. TestMap
stops, and names each difference, when the repository, commit, task, gaps, numbers of each group, selection strategy,
candidate limit, or coverage thresholds differ. It also stops when a method of the list isn't in the code or can't be chosen any more,
and names each one with the reason. Provider, model, budget,
evaluation-lane, and tool settings may differ because they are the dimensions being compared.

Modes:

- `disabled` (the default): select candidates for this experiment, and save them under the name of the run.
- `create`: save a new list; stop before anything is measured if it already has a file for this
  repository and commit.
- `reuse`: use a saved list; never silently choose other methods.

A list is a folder with one file for each repository and commit, so a study of many repositories can run them side by
side. The folder is `candidate-lists/<Id>` in the output folder, or `Folder` when it is set. The file is written once
and never changed:

```yaml
schema_version: 3
name: custom-model-study-cohort-a
repository: owner/repo
commit: 0f1e2d3c4b5a69788796a5b4c3d2e1f001234567
selection:
  task: add-tests
  candidate_limit: 10
  gaps: Both
  random_seed: 20261115
candidates:
- path: src/Shop/Order.cs
  id: M:Shop.Order.Add(System.Int32)
  group: Coverage
```

The example leaves out some settings. A method is named by its file and the id that the compiler gives it, so the list
fits any database of the same commit. To use it on another computer, copy the folder. The run saves the name of the file
and its checksum, `candidate_list` and `candidate_list_sha256`, in the database and in the result file. Runs with the
same checksum worked from the same list.

## Provider And Model Overrides

Regular LLM generation:

- `TestingConfig.GenerationConfig.Provider` selects the default provider.
- `AiProviderConfig.<Provider>.Model` supplies the default model.
- Experiment mode can restrict providers with `ExperimentConfig.IncludeProviders`.
- `ExperimentConfig.PreferredProvider` affects ordering when more than one provider is usable.

Tool generation:

- `ExperimentConfig.Tools[].Provider` overrides the generation provider for that tool.
- `ExperimentConfig.Tools[].Model` overrides the provider model for that tool.
- `ExperimentConfig.Tools[].Environment` is applied last and can override native tool env vars.

Model mapping by tool:

| Tool | Config field | Container env |
|---|---|---|
| `codex` | `Tools[].Model` | `CODEX_MODEL` |
| `claude` | `Tools[].Model` | `CLAUDE_MODEL` |
| `gemini` | `Tools[].Model` | `GEMINI_MODEL` |
| `aider` | `Tools[].Model` | `AIDER_MODEL` |
| `mini-swe-agent` | `Tools[].Model` | `MINI_MODEL` |
| `openhands` | `Tools[].Model` | `LLM_MODEL` |
| `copilot` | `Tools[].Model` | `COPILOT_MODEL` (passed as `--model`) |

For `aider`, `mini-swe-agent`, and `openhands`, TestMap prefixes model names when needed:

```text
Provider=Anthropic + Model=claude-sonnet-4-6
=> anthropic/claude-sonnet-4-6
```

For `copilot`, the model id must come from the Copilot CLI's own catalog (`gpt-5.2`,
`gpt-5.3-codex`, `claude-sonnet-4.6`, `claude-haiku-4.5`, ...) and is never provider-prefixed. The
runner passes it as `--model`, which outranks `COPILOT_MODEL`, the settings file, and the CLI
default. When the attempt's telemetry reports the model that actually served the request, that
observed value is what TestMap records on the attempt, so a silent server-side substitution shows up
in results instead of being masked by the configured value.

### Copilot With Your Own Provider (BYOK)

Copilot CLI can talk to a non-GitHub endpoint, so it can be pointed at the same custom or local
model as `mini-swe-agent`. TestMap enables this whenever the tool resolves a base URL, from
`Tools[].Endpoint` or from a `CustomOpenAi`/`Ollama` provider block:

| Resolved value | Container env |
|---|---|
| `Tools[].Model` | `COPILOT_MODEL` (passed as `--model`) |
| `Tools[].Endpoint` or provider endpoint | `COPILOT_PROVIDER_BASE_URL` |
| Provider id | `COPILOT_PROVIDER_TYPE` (`anthropic`, otherwise `openai`) |
| Provider API key | `COPILOT_PROVIDER_API_KEY` |

```json
{
  "Id": "copilot",
  "ImageKey": "copilot",
  "Provider": "CustomOpenAi",
  "Model": "gpt-oss-120b",
  "Endpoint": "https://llm-api.example.edu/api/",
  "RequiredEnvironmentVariables": ["GITHUB_COPILOT_TOKEN", "CUSTOM_API_KEY"]
}
```

Notes:

- With no endpoint resolved, none of the `COPILOT_PROVIDER_*` variables are set and Copilot stays on
  GitHub-hosted models.
- The model is mandatory in BYOK mode; Copilot has no default for a provider it does not host, and
  the runner fails the attempt rather than letting the CLI error mid-run.
- The API key is optional so unauthenticated local servers (Ollama, vLLM) work.
- Azure OpenAI is not a TestMap provider. Reach it by setting `COPILOT_PROVIDER_TYPE` to `azure` in
  the tool's `Environment` block, with the deployment URL as the endpoint.
- BYOK models must support tool calling and streaming; Copilot errors out otherwise.
- `GITHUB_COPILOT_TOKEN` is still required: it authenticates the CLI itself, not the model calls.
- Endpoints are resolved inside the container, so a host-local server needs
  `http://host.docker.internal:<port>` rather than `localhost`. That holds for the agents with an image of their own. For
  the ones in the repository's image TestMap makes the calls itself, and takes both names for this machine.

Native environment overrides win:

```json
{
  "Id": "aider",
  "Model": "claude-sonnet-4-6",
  "Environment": {
    "AIDER_MODEL": "anthropic/custom-model"
  }
}
```

## Tool Secrets

Use `RequiredEnvironmentVariables` to fail early when a tool secret is missing.

Example:

```json
{
  "Id": "copilot",
  "ImageKey": "copilot",
  "Provider": "OpenAi",
  "Model": "gpt-5.2",
  "RequiredEnvironmentVariables": ["GITHUB_COPILOT_TOKEN"]
}
```

Secrets are passed to containers but are not persisted in attempt metadata. Tool attempts write
diagnostic files such as `runner-env.txt` that indicate whether a secret was set without printing the
secret value.

## Experimental Options To Keep Off By Default

Use these deliberately:

- `ExperimentConfig.StepAblation.Enabled`: multiplies matrix size quickly. Planning steps can only be left out with
  `EnableSpeculativePlanning` on, because the one-step prompt has none, so an experiment with it off doesn't start.
- `ExperimentConfig.CompareHistoryModes`: useful for studies, noisy for routine runs.
- Multi-step speculative planning flags: useful for prompt research, less reliable than one-shot
  Basic Extension.
- Agent tool lanes: useful for comparison, but require Docker images and tool-specific credentials.
- Large `CandidateLimit` values: expensive and harder to inspect.
- Candidate cohort `create`/`reuse`: use for controlled multi-run studies; leave disabled for normal
  one-off runs.

Start with `CandidateLimit: 1`, one provider, one budget mode, and either the TestMap lane or one
tool lane.

## Pinned Experiment Input

For `experiment`, set `RuntimeConfig.FilePaths.TargetFilePath` to a schema v1 YAML manifest. A plain
URL file is rejected in measured mode. `AnalyzeLatestCommit` does not override a manifest commit.

Revision-scoped locations are derived as:

```text
<TempDirPath>/<owner>/<repository>/<resolved-commit>/
<OutputDirPath>/<owner>/<repository>/<resolved-commit>/analysis.db
<OutputDirPath>/<owner>/<repository>/<resolved-commit>/artifacts/
<OutputDirPath>/project-validation.csv
<LogsDirPath>/YYYY-MM-DD/HH-mm-ss_<owner>-<repository>/run.log
```

The checked-in `TestMap/Config/pinned-target-experiment.example.json` points at a two-target smoke
manifest. Replace its provider/evaluation settings for the intended lane matrix; do not edit a
manifest already used by a measured run.
