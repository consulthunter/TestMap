# Database

TestMap saves what it finds in one SQLite file for each repository and commit, `analysis.db`
([where it is](../CONFIG.md#runtimeconfig)). This page says what each table holds and who reads it. A table that
nothing reads doesn't belong in the layout.

To calculate with a study, use [the exported tables](tables.md) and not the database: they stay the same when the layout
changes, or say with their version that they don't.

## Versions

**TestMap 4 opens only databases that were made with the layout of its own build.** With one from TestMap 3, or from
an earlier build of TestMap 4, a run stops with a message that names the file, and changes nothing in it. There is no
conversion: choose another `OutputDirPath` and collect the repository again. TestMap 3 can still open its own.

The layout is one migration, `Version4Layout`. No study uses version 4 yet, so a change of the layout doesn't add a
migration. It makes this one anew, with another date in its id, and by that id an older database is known. From the
first study on, a change is a migration after it, and TestMap applies those by itself when it opens a database.

**What is collected is saved once more, in a database that nothing writes to any more.** The `analysis.db` in an output folder
is a copy of it, or the one that it was copied from ([saved databases](../SETUP.md#saved-databases)). A new layout can't use
it, so the repository is collected again.

To make it anew, remove the files in `TestMap.Core/Migrations` and run `dotnet ef migrations add Version4Layout --project
TestMap.Core --startup-project TestMap`.

A database holds one repository at one commit. What names it is in `projects`, once. The other tables don't repeat it, and
every row in them belongs to that project.

## Links

A column whose name ends in `_id` and that holds a number is the id of a row in another table. SQLite checks each of them,
and each has an index.

**Unknown is empty,** never 0: a mutant outside of every method, or a result whose test wasn't found.

**What a delete does:**

- Rows that only describe another one go with it: the coverage in a report, the steps of an attempt, the methods of a type.
- A measurement stays when the method or project it names goes, and that column becomes empty.
- A row of a study stops the delete of what it names. A method that was chosen, or a run that an attempt was compared
  with, can't be deleted before the study.

**The same thing is saved once,** and a second row is refused:

| Table | The same row when these are the same |
|---|---|
| `csharp_solutions`, `csharp_projects` | the path |
| `files` | the path, and the attempt it comes from |
| `objects` | file, `signature`, and the attempt it comes from |
| `members` | type, `signature`, and the attempt it comes from |
| `invocations` | calling method, position, and the method that it reaches |
| `code_metrics` | the type or the method |
| `test_results` | run, assembly, framework, `test_id`, result file and `repeat_number` |
| `attempts` | item and `attempt_number` |
| `attempt_tests` | attempt and method |
| `attempt_checks` | attempt and `name` |

An item that was stopped and starts again makes its attempts again. The earlier ones stay, but don't belong to the item
any more: their item is empty. An attempt that stopped halfway has no `ended_at` either, and no result. Nothing counts it.

## The repository's rows and an attempt's

**An attempt never changes or removes a row of the repository.** The code of the repository is analyzed again after each
attempt, and what the attempt added or changed is saved beside it, under the attempt's id:

| Table | What an attempt adds |
|---|---|
| `files`, `objects` | only a new file and a new type |
| `members` | each method, property or field that is new or has another text |
| `mutants` | each mutant of a member that the attempt added or changed |
| `invocations`, `code_metrics`, `test_smells`, `test_assertion_strengths`, `source_test_mappings` | rows for those types and members only, and they belong to whom the type or member belongs |

`files`, `objects`, `members` and `mutants` say whose row it is, in `origin_kind` and `origin_attempt_id`.

`origin_kind` is `Baseline` for the repository's own rows, `LlmAttempt` for a model and `ToolAttempt` for an agent. A test
that the `generate` command made is an `LlmAttempt` without an id. So the repository alone is
`WHERE origin_kind = 'Baseline'`, and an attempt that changes nothing adds nothing here.

What follows from that:

- A type of the repository keeps the text, lines and metrics it has at the commit, also when an attempt adds a test to it.
  The file as a model's attempt left it is in `attempts.modified_file_contents`.
- A line number of a repository's row is that of the commit, not of the file after the attempt.
- What an attempt causes on code that it left alone isn't saved, such as a smell of a whole class of the repository.
- The coverage of an attempt's run goes to the repository's row of a method, so before and after have the same `member_id`,
  also when the attempt changed the method. A method that the attempt itself added to production code has none.
- The mutants of an attempt's run are the repository's as long as the text of their method is the same. In a method that the
  attempt added or changed they are the attempt's.

## Paths

Paths start at the top of the repository, with `/` between folders, so they mean the same on another computer. TestMap
makes full paths of them when it reads them. Two kinds stay as they are: `projects.directory_path` and
`projects.database_path`, which say where the checkout and the database are, and paths that lead out of the repository,
such as the logs of a run. A method's file is found through its type, a result's project by its id: other tables don't
repeat those paths. Coverage keeps the file that the report names, because it can be one that isn't in `files`. So does a
mutant that lies in no known method.

## The repository

| Table | One row for | Read by |
|---|---|---|
| `projects` | the repository, with its address and commit | everything |
| `csharp_solutions` | a solution | tracing calls from tests to methods, prompts |
| `csharp_projects` | a C# project, whether it holds tests, and what its project says. `build_targets` are all its target frameworks on Linux, and `default_build_target` is the one that [its code is read for](rules.md#project-framework). `solution_id` is the solution it is analyzed with | choosing methods, prompts, the project of a result |
| `solution_projects` | a project in a solution. A project can be in several | `Analysis/` |
| `project_references` | a project that refers to another one of the repository | `Analysis/` |
| `files` | a source file, of the repository or added by an attempt | choosing methods, prompts, code metrics |
| `objects` | a class or another type in one file. A partial type has one for each file that declares it. `signature` is the compiler's id, with the outer types and the number of type parameters: ``T:Shop.Order.Line`1`` | choosing methods, prompts, code metrics |
| `members` | a method, property or field, of the repository or in the version an attempt left it in. `signature` is the compiler's id, and names the same method in the database of another run too. For a test: its framework and how it was found ([rules](rules.md#test)) | choosing methods, prompts, results |
| `invocations` | a call in a method, and a method that it reaches. `link_kind` is `Possible` when it can also reach another | choosing methods, prompts, `Analysis/` |
| `code_metrics` | the code metrics of a type or of a method. Only one of `object_id` and `member_id` is set | results, `Analysis/` |
| `source_test_mappings` | a test and a method that it reaches, how the link was found, and whether Stryker's report agrees ([links](../components/measurements.md#links-from-tests-to-methods)) | choosing methods, prompts, `Analysis/` |
| `source_test_mapping_trace_steps` | a step on the way from that test to the method | `Analysis/` |
| `test_smells` | a smell of a test, or of a whole class: then only `object_id` is set | prompts, results, `Analysis/` |
| `test_assertion_strengths` | a test's assertions, counted ([assertions](../ASSERTIONS.md)) | results |

## Runs and measurements

| Table | One row for | Read by |
|---|---|---|
| `environment_records` | an answer about the environment, with its source ([rules](rules.md#environment)), and what the database was collected with ([rule](rules.md#collection)) | `project-validation.csv`, experiments that start from what is collected |
| `test_detection_differences` | a test that ran and wasn't found, or was found and never ran ([rules](rules.md#found-tests)) | the log, and you |
| `test_runs` | a run of tests | choosing methods, results, `Analysis/` |
| `test_results` | a test in such a run, with its test project and framework. `test_id` is the id in the result file, `method_id` is its [method](rules.md#result-method), and `repeat_number` counts results with the same id: NUnit gives cases with the same arguments one id | choosing methods, results, `Analysis/` |
| `coverage_reports` | a coverage report | choosing methods, results, `Analysis/` |
| `object_coverages` | the coverage of a type | `Analysis/` |
| `member_coverages` | the coverage of a method | choosing methods, results, `Analysis/` |
| `coverage_gaps` | a line without coverage, of one row in `member_coverages`. The `get` and the `set` of a property have their own | prompts, `Analysis/` |
| `mutation_testing_reports` | a mutation report, and where [Stryker's own](#strykers-reports) is | results, `Analysis/` |
| `mutants` | a [mutant](#mutants), once for all reports | prompts, results, `Analysis/` |
| `mutant_results` | what one report says about a mutant: its status, and the number that Stryker gave it there | prompts, choosing methods, `Analysis/` |
| `mutant_tests` | a test that ran the mutant in that report, and whether it `killed` it | prompts, and you |

## Experiments

| Table | One row for | Read by |
|---|---|---|
| `experiment_runs` | an experiment on this repository | resuming, `Analysis/` |
| `experiment_matrix_work_items` | a method with one model or tool and its settings | resuming, `Analysis/` |
| `candidate_inventory` | a method, a test or something else that an experiment looked at when it [chose](#selections) what to work on, and why it can or can't be chosen | choosing, `Analysis/` |
| `candidate_tests` | a test of a group that was looked at | resuming |
| `candidate_methods` | what a run works on, nearly always a method. It points to its row in `candidate_inventory` | resuming, results, `Analysis/` |
| `candidate_baselines` | the measurements of a method before any attempt. `stable_key` ends in what it was measured with | resuming, results, `Analysis/` |
| `attempts` | an [attempt](#attempts) of a model or an agent | resuming, `Analysis/` |
| `attempt_steps` | a step of it: a prompt and its answer, or what an agent did | `Analysis/` |
| `attempt_tests` | a test that it added or changed, with its method and the link to the method under test | results, `Analysis/` |
| `attempt_checks` | a [condition](rules.md#smell-outcome) that the task had for the attempt besides passing tests, with whether it `held` and the numbers before and after. `reduce-tests` also saves numbers that no condition is about: they have no `held` and no `detail`. `add-tests` has none | results, `Analysis/` |

## Selections

Every experiment keeps what it looked at: `candidate_inventory` has one row for each thing and `experiment_run_id`. The
rows of a run never change after it chose. Without an `experiment_run_id` they are the last selection outside an
experiment, of `collect-tests` or `generate-tests`, and the next one replaces only those.

[The task](rules.md#tasks) decides what that is, and `task` has its name, here and in `experiment_runs` and
`experiment_matrix_work_items`. `subject_kind` says what kind of thing the row is about:

- **`Method`:** `source_member_id`. `existing_test_member_id` is the test that serves as its example.
- **`Test`:** `existing_test_member_id`. `source_member_id` is the method that it is measured with.
- **`TestGroup`:** `subject_name`, with its tests in `candidate_tests`.
- **`Bug`:** `subject_name`, and `source_member_id` when the method is known.

For a task that looks for [gaps](rules.md#gap), `has_coverage_gap` and `has_mutation_gap` say what the tests of the method
leave open, and are empty when it wasn't measured. `gap_group` is the group that it counts in, `Coverage`, `Mutation` or `Untested`, and
empty when it has no gap that was asked for. Such a method has its row too, with the reason. `gap_reason` has both gaps in
words.

`add-tests` works on methods, `remove-smell` on tests, and `reduce-tests` on groups of tests. Bugs have a place already, so that a
new task doesn't make older databases unreadable.

`candidate_methods` holds the choice and nothing else. A resumed run chooses nothing itself: it points to the rows of the
run it goes on with. The reasons of one method in every experiment:

```sql
SELECT experiment_run_id, is_experiment_eligible, ineligibility_reason, metric_driven_score, metric_selection_reason
FROM candidate_inventory
WHERE source_member_id = :method
ORDER BY id;
```

`Analysis/` reads the newest selection where it wants one row for a method.

Every experiment saves its choice as a list in [a file](../CONFIG.md#candidate-cohorts-and-chained-runs) too, with the
settings that it was made with. `experiment_runs` has the name and the checksum, and both are empty when nothing was chosen.

## Attempts

A model and an agent write the same table, and `kind` says which it was: `Model` or `Agent`. The row is there before the
attempt starts, because what the attempt adds to the code is saved under its id.

- **Empty means that it has no meaning or isn't known,** and never 0. An agent has no `answer`, and a model has no
  `exit_code`.
- **The settings are those of the item:** provider, model, approach, budget and steps. `effective_profile_json` of the item
  has all of them for a model, also the temperature. For an agent, `ablation_variant_id` is its id in the config.
- **The change isn't saved,** only the scores before and after. Subtract them where `coverage_measurement_status` or
  `mutation_measurement_status` is `Paired`. With `ScopeMismatch` the two runs measured different code.
- **`status`** says how the attempt ended, with its own words for each kind: `CompilationFailed` for a model,
  `ToolCrashed` or `TimedOut` for an agent. **`compiled`** and **`passed`** mean the same for both, and are empty when it
  never came that far. **`outcome`** is the [rule's result](rules.md#outcome). [`failure_kind`](rules.md#failure-kind),
  `failure_stage` and `failure_category` mean the same for both too. They are empty for an agent that wasn't measured.
- **`parent_attempt_id`** is the attempt that a repair tries to repair.
- **An agent's files** are in the folder `artifact_path`: its logs, the diff and the prompt.

The first step of an agent is its prompt. The steps after it come from its log: the text it wrote, and each tool it used,
with what it passed and what came back. Claude Code, Codex, Gemini CLI and mini-swe-agent have such a log. OpenHands,
Copilot and Aider have only the prompt here. A text of more than 10,000 characters is cut, and the log has all of it.
The steps of an agent have no times and tokens of their own.

## Mutants

A mutant is known by its method, its place in the method, the mutator and the replacement. So a second run on the same code
adds rows to `mutant_results` and none to `mutants`.

- **The place** is counted from the first line of the method, which is 0. A line that an attempt adds above the method
  doesn't change it. TestMap finds the method by its text in the code that Stryker saw.
- **Stryker's number** depends on the code. Don't compare it between reports. Compare `mutant_id`.
- **A test with several cases** is one row in `mutant_tests`. It killed the mutant when one of its cases did.
- **All tests that kill a mutant** are there, not only the first one, because Stryker runs with `--disable-bail`.
  `mutation_testing_reports.ran_all_tests` says so for each report. A test that reached the mutant and has `killed` = 0
  nearly always passed with it; about two in a hundred killing tests are missing by accident. For a mutant that timed out
  nobody knows, since Stryker lists no test for it.
- **Tests that TestMap didn't find** in the code have no row. `other_tests_reached` and `other_tests_killed` count them,
  and are empty when Stryker doesn't say which tests ran the mutant.
- **Without a method,** a mutant has its `file_path`, and its place counts from the top of the file.

What an attempt newly killed, and with which tests:

```sql
SELECT mutant.id, mutant.original_code, mutant.replacement, test.name AS killed_by
FROM mutant_results after
JOIN mutant_results before ON before.mutant_id = after.mutant_id
JOIN mutants mutant ON mutant.id = after.mutant_id
LEFT JOIN mutant_tests killer ON killer.mutant_result_id = after.id AND killer.killed
LEFT JOIN members test ON test.id = killer.test_member_id
WHERE before.mutation_testing_report_id = :report_before AND before.status = 'Survived'
  AND after.mutation_testing_report_id = :report_after AND after.status IN ('Killed', 'Timeout');
```

A mutant that timed out has no killer. The reports are the ones of the attempt's two test runs,
`attempts.baseline_test_run_id` and `attempts.test_run_id`.

`mutant_tests` is by far the largest table: one report of a small library has a hundred thousand rows. It has no row
number of its own (`WITHOUT ROWID`), which halves it.

## Stryker's reports

Stryker's report of each run is kept as it came, compressed, in a folder beside the database:

```text
<folder of analysis.db>/mutation-reports/<run>/<report>.json.gz
```

`mutation_testing_reports.report_path` says where, from the folder of the database. A saved database has them too, and so has
each copy. TestMap doesn't read the file again:
what it says about the mutants is in the tables above. It is for everything else that Stryker writes, such as the source
of each file. If it can't be saved, the log says so and the path is empty, and the measurement still counts.

## Columns that nothing reads

A column that nothing reads doesn't belong in the layout either, unless it is in this list. These say something about a
result that can't be found out afterwards. Reading means a query of TestMap or of `Analysis/`. Looking whether a value
changed before it is saved again doesn't count.

| Columns | Why they stay |
|---|---|
| `attempts`: `access_path_json`, `timeout_seconds`, `image_name`, `tool_version`, `reported_model`, `parent_attempt_id`, `patch_application_outcome`, `exit_code`, `artifact_path` | how a result came about |
| `attempts`: `status`, `compiled`, `passed`, `outcome`, `failure_kind`, `failure_stage`, `failure_category`, `failure_summary`, `error_message`, `workspace_integrity_status` | how the attempt ended. The result file has most of it, and here it can be queried together with the code |
| `attempts`: `coverage_before`, `coverage_after`, `coverage_measurement_status`, `mutation_score_before`, `mutation_score_after`, `mutation_measurement_status`, `measurement_policy_version` | what was measured, for the same reason |
| `attempts`: `input_tokens`, `output_tokens`, `usage_status`, `usage_source`, `usage_policy_version`, `started_at`, `generation_seconds`, `validation_seconds`, `total_seconds` | what the attempt used, for the same reason |
| `attempts`: `changed_files_count`, `production_files_changed`, `test_files_changed`, `project_files_changed`, `deleted_files_count` | what an agent changed, for the same reason |
| `attempt_steps`: `step_name`, `status`, `skip_reason`, `started_at`, `ended_at`, `response`, `success`, `error_message`, `input_tokens`, `output_tokens`, `usage_status`, `usage_source`, `usage_policy_version` | what a model answered or an agent did, and what the step used |
| `attempt_tests`: `test_name` | the name of a test that never became part of its project, and so has no method |
| `experiment_runs`: `candidate_limit`, `materialized_at_utc` | how a run was set up |
| `experiment_matrix_work_items`: `completed_at`, `effective_profile_json` | when an item was done, and all settings of a model |
| `candidate_inventory`: `ineligibility_reason`, `has_coverage_gap`, `has_mutation_gap`, `gap_group`, `gap_reason`, `context_evidence_summary`, `existing_test_method_name`, `baseline_test_run_id`, `test_state_reason`, `expected_metric_delta`, `metric_guardrail_status`, `metric_selection_reason` | why a method could or couldn't be chosen |
| `members`: `test_detection`, `test_detection_reason` | why something counts as a test |
| `test_detection_differences`: `test_assembly` | where a test ran that wasn't found |
| `test_assertion_strengths`: `strength_rules`, `attempt_test_id` | which rules gave the label, and for which attempt |
| `test_smells`: `analyzed_at_utc` | when the smell was found |
| `coverage_reports`: `collection_metadata_json` | how coverage was collected |
| `mutant_tests`: `killed` | which test did the work |
| `mutation_testing_reports`: `ran_all_tests` | whether `mutant_tests` has all tests that killed a mutant, or only the first ones |
| `mutant_results`: `other_tests_reached`, `other_tests_killed` | whether `mutant_tests` is complete |
