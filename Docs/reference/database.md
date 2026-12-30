# Database

TestMap saves what it finds in one SQLite file for each repository and commit, `analysis.db`
([where it is](../CONFIG.md#runtimeconfig)). This page says what each table holds and who reads it. A table that
nothing reads doesn't belong in the layout.

## Versions

**TestMap 4 opens only databases that were made with the layout of its own build.** With one from TestMap 3, or from
an earlier build of TestMap 4, a run stops with a message that names the file, and changes nothing in it. There is no
conversion: choose another `OutputDirPath` and collect the repository again. TestMap 3 can still open its own.

The layout is one migration, `Version4Layout`. No study uses version 4 yet, so a change of the layout doesn't add a
migration. It makes this one anew, with another date in its id, and by that id an older database is known. From the
first study on, a change is a migration after it, and TestMap applies those by itself when it opens a database.

To make it anew, remove the files in `TestMap/Migrations` and run `dotnet ef migrations add Version4Layout --project
TestMap`.

A database holds one repository at one commit. What names it is in `projects`, once. The other tables don't repeat it, and
every row in them belongs to that project.

## Links

A column whose name ends in `_id` and that holds a number is the id of a row in another table. SQLite checks each of them,
and each has an index. Only `origin_attempt_id` of `files`, `objects` and `members` isn't checked yet. It means one of
two tables until [#119](https://github.com/consulthunter/testmap/issues/119).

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
| `generation_attempts`, `tool_attempts` | item and `attempt_number` |

An item that was stopped and starts again makes its attempts again. The earlier ones stay, but don't belong to the item
any more: their item is empty. An attempt of a model that stopped halfway has no `end_time` either, and no result. Nothing
counts it.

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
  The file as a model's attempt left it is in `generation_attempts.modified_file_contents`.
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
| `csharp_projects` | a C# project, whether it holds tests, and what its project file says. `solution_id` is the solution it is analyzed with | choosing methods, prompts, the project of a result |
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
| `environment_records` | an answer about the environment, with its source ([rules](rules.md#environment)) | `project-validation.csv`, experiments that use earlier results |
| `test_detection_differences` | a test that ran and wasn't found, or was found and never ran ([rules](rules.md#found-tests)) | the log, and you |
| `test_runs` | a run of tests | choosing methods, results, `Analysis/` |
| `test_results` | a test in such a run, with its test project and framework. `test_id` is the id in the result file, and `repeat_number` counts results with the same id: NUnit gives cases with the same arguments one id | choosing methods, results, `Analysis/` |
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
| `candidate_inventory` | a method that was looked at, and why it can or can't be chosen | choosing methods, `Analysis/` |
| `candidate_methods` | a method that was chosen | resuming, results, `Analysis/` |
| `candidate_cohorts` | a saved list of methods for several runs | runs that reuse it |
| `candidate_cohort_members` | a method in such a list | runs that reuse it |
| `candidate_baselines` | the measurements of a method before any attempt. `stable_key` ends in what it was measured with | resuming, results, `Analysis/` |
| `generation_attempts` | an attempt of a model | resuming, results, `Analysis/` |
| `generation_steps` | a step of such an attempt | results, `Analysis/` |
| `generated_test_executions` | what came of such an attempt | results, `Analysis/` |
| `tool_attempts` | an attempt of an agent | resuming, results, `Analysis/` |
| `tool_attempt_generated_tests` | a test that such an attempt added or changed | results, `Analysis/` |

## Mutants

A mutant is known by its method, its place in the method, the mutator and the replacement. So a second run on the same code
adds rows to `mutant_results` and none to `mutants`.

- **The place** is counted from the first line of the method, which is 0. A line that an attempt adds above the method
  doesn't change it. TestMap finds the method by its text in the code that Stryker saw.
- **Stryker's number** depends on the code. Don't compare it between reports. Compare `mutant_id`.
- **A test with several cases** is one row in `mutant_tests`. It killed the mutant when one of its cases did.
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

A mutant that timed out has no killer. The reports are the ones of the attempt's two test runs:
`tool_attempts.targeted_baseline_id` and `post_attempt_test_run_id` for an agent,
`generated_test_executions.baseline_test_run_id` and `test_run_id` for a model.

`mutant_tests` is by far the largest table: one report of a small library has a hundred thousand rows. It has no row
number of its own (`WITHOUT ROWID`), which halves it.

## Stryker's reports

Stryker's report of each run is kept as it came, compressed, in a folder beside the database:

```text
<folder of analysis.db>/mutation-reports/<run>/<report>.json.gz
```

`mutation_testing_reports.report_path` says where, from the folder of the database. TestMap doesn't read the file again:
what it says about the mutants is in the tables above. It is for everything else that Stryker writes, such as the source
of each file. If it can't be saved, the log says so and the path is empty, and the measurement still counts.

## Columns that nothing reads

A column that nothing reads doesn't belong in the layout either, unless it is in this list. These say something about a
result that can't be found out afterwards. Reading means a query of TestMap or of `Analysis/`. Looking whether a value
changed before it is saved again doesn't count.

| Columns | Why they stay |
|---|---|
| `generation_attempts`: `base_commit`, `effective_profile_json`, `effective_profile_hash`, `temperature`, `parent_attempt_id`, `applied_using_count`, `applied_helper_count` | how a model's result came about |
| `tool_attempts`: `base_commit`, `effective_profile_hash`, `image_key`, `image_name`, `tool_version`, `exit_code`, `completed_at` | how an agent's result came about |
| `tool_attempts`: `stdout_log_path`, `stderr_log_path`, `jsonl_log_path` | where an agent's logs are |
| `generation_steps`: `response`, `tokens_used` | what a model answered, and what the step used |
| `experiment_runs`: `candidate_limit`, `materialized_at_utc` | how a run was set up |
| `experiment_matrix_work_items`: `completed_at` | when an item was done |
| `candidate_cohorts`: `candidate_limit`, `random_seed`, `selection_strategy` | how a saved list of methods was made |
| `candidate_inventory`: `ineligibility_reason`, `context_evidence_summary`, `existing_test_method_name`, `baseline_test_run_id`, `test_state_reason`, `expected_metric_delta`, `metric_guardrail_status`, `metric_selection_reason` | why a method could or couldn't be chosen |
| `candidate_methods`: `test_state_reason`, `expected_metric_delta`, `metric_guardrail_status`, `metric_selection_reason` | why a method was chosen |
| `members`: `test_detection`, `test_detection_reason` | why something counts as a test |
| `test_detection_differences`: `test_assembly` | where a test ran that wasn't found |
| `test_assertion_strengths`: `strength_rules`, `generated_test_execution_id` | which rules gave the label, and for which attempt |
| `test_smells`: `analyzed_at_utc` | when the smell was found |
| `coverage_reports`: `collection_metadata_json` | how coverage was collected |
| `mutant_tests`: `killed` | which test did the work |
| `mutant_results`: `other_tests_reached`, `other_tests_killed` | whether `mutant_tests` is complete |
