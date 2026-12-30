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

## The repository

| Table | One row for | Read by |
|---|---|---|
| `projects` | the repository, with its address and commit | everything |
| `csharp_solutions` | a solution | tracing calls from tests to methods, prompts |
| `csharp_projects` | a C# project, whether it holds tests, and what its project file says | choosing methods, prompts |
| `files` | a source file | choosing methods, prompts, code metrics |
| `objects` | a class or another type in one file. A partial type has one for each file that declares it. `signature` is the compiler's id, with the outer types and the number of type parameters: ``T:Shop.Order.Line`1`` | choosing methods, prompts, code metrics |
| `members` | a method, property or field, in the version an attempt left it in. `signature` is the compiler's id, and names the same method in the database of another run too. For a test: its framework and how it was found ([rules](rules.md#test)) | choosing methods, prompts, results |
| `invocations` | a call in a method, and a method that it reaches. `link_kind` is `Possible` when it can also reach another | choosing methods, prompts, `Analysis/` |
| `code_metrics` | the code metrics of a method or type | results, `Analysis/` |
| `source_test_mappings` | a test and a method that it reaches, how the link was found, and whether Stryker's report agrees ([links](../components/measurements.md#links-from-tests-to-methods)) | choosing methods, prompts, `Analysis/` |
| `source_test_mapping_trace_steps` | a step on the way from that test to the method | `Analysis/` |
| `test_smells` | a smell in a test | prompts, results, `Analysis/` |
| `test_assertion_strengths` | a test's assertions, counted ([assertions](../ASSERTIONS.md)) | results |

## Runs and measurements

| Table | One row for | Read by |
|---|---|---|
| `environment_records` | an answer about the environment, with its source ([rules](rules.md#environment)) | `project-validation.csv`, experiments that use earlier results |
| `test_detection_differences` | a test that ran and wasn't found, or was found and never ran ([rules](rules.md#found-tests)) | the log, and you |
| `test_runs` | a run of tests | choosing methods, results, `Analysis/` |
| `test_results` | a test in such a run | choosing methods, results, `Analysis/` |
| `coverage_reports` | a coverage report | choosing methods, results, `Analysis/` |
| `object_coverages` | the coverage of a type | `Analysis/` |
| `member_coverages` | the coverage of a method | choosing methods, results, `Analysis/` |
| `coverage_gaps` | a line without coverage | prompts, `Analysis/` |
| `mutation_testing_reports` | a mutation report, and where [Stryker's own](#strykers-reports) is | results, `Analysis/` |
| `mutants` | a mutant, with the tests that covered and killed it | prompts, results, `Analysis/` |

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

## Stryker's reports

Stryker's report of each run is kept as it came, compressed, in a folder beside the database:

```text
<folder of analysis.db>/mutation-reports/<run>/<report>.json.gz
```

`mutation_testing_reports.report_path` says where, from the folder of the database. TestMap doesn't read the file again:
the mutants are in `mutants`. It is for everything else that Stryker writes, such as the source of each file and the
names of the tests. If it can't be saved, the log says so and the path is empty, and the measurement still counts.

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
| `candidate_inventory`: `ineligibility_reason`, `context_evidence_summary`, `existing_test_method_name`, `baseline_run_id`, `test_state_reason`, `expected_metric_delta`, `metric_guardrail_status`, `metric_selection_reason` | why a method could or couldn't be chosen |
| `candidate_methods`: `test_state_reason`, `expected_metric_delta`, `metric_guardrail_status`, `metric_selection_reason` | why a method was chosen |
| `members`: `test_detection`, `test_detection_reason` | why something counts as a test |
| `test_detection_differences`: `test_project` | where a test ran that wasn't found |
| `test_assertion_strengths`: `strength_rules`, `generated_test_execution_id` | which rules gave the label, and for which attempt |
| `test_smells`: `analyzed_at_utc` | when the smells were looked for |
| `coverage_reports`: `collection_metadata_json` | how coverage was collected |
| `mutants`: `killed_by` | becomes a table in [#118](https://github.com/consulthunter/testmap/issues/118) |
