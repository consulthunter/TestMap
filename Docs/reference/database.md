# Database

TestMap saves what it finds in one SQLite file for each repository and commit, `analysis.db`
([where it is](../CONFIG.md#runtimeconfig)). This page says what each table holds and who reads it. A table that
nothing reads doesn't belong in the layout.

## Versions

**TestMap 4 opens only databases it made itself.** With one from TestMap 3, or from a build before this layout was
settled, a run stops with a message that names the file, and changes nothing in it. There is no conversion: choose
another `OutputDirPath` and collect the repository again. TestMap 3 can still open its own.

The layout is the migration `Version4Layout`, and a later change adds a migration after it. TestMap applies those by
itself when it opens a database:

| Migration | What it does |
|---|---|
| `RemovePromptLabels` | drops the columns that held a test's category and intent, and what prompts said about the branches and inputs of a method |
| `TestDetection` | adds a test's framework and how it was found to `members`, and the table `test_detection_differences` |
| `LookupIndexes` | adds indexes for the searches that ran through a whole table, and drops the ones that a longer index covers. No row changes |

## The repository

| Table | One row for | Read by |
|---|---|---|
| `projects` | the repository, with its address and commit | everything |
| `csharp_solutions` | a solution | tracing calls from tests to methods, prompts |
| `csharp_projects` | a C# project, whether it holds tests, and what its project file says | choosing methods, prompts |
| `files` | a source file | choosing methods, prompts, code metrics |
| `objects` | a class or another type | choosing methods, prompts, code metrics |
| `members` | a method, property or field, in the version an attempt left it in. For a test: its framework and how it was found ([rules](rules.md#test)) | choosing methods, prompts, results |
| `member_relationships` | one member that uses another | choosing methods, prompts |
| `invocations` | a call in a method | choosing methods, prompts, `Analysis/` |
| `code_metrics` | the code metrics of a method or type | results, `Analysis/` |
| `source_test_mappings` | a test and a method that it reaches | choosing methods, prompts, `Analysis/` |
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
| `mutation_testing_reports` | a mutation report | results, `Analysis/` |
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
