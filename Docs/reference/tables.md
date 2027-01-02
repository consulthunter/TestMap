# Exported tables

`testmap export tables` writes a study as plain files, to calculate with it in Python, R or a spreadsheet:

```text
testmap export tables --config <the study's config> --output <a new folder>
```

This page is written from the code. Don't edit it. Change the text in `ExportedTables`, then run the unit tests
with `TESTMAP_UPDATE_DOCS=1`, which writes it again.

**Don't publish the folder.** It has the code of the repositories, prompts, answers and logs, and a log can hold a key.

## What is in it

| | |
|---|---|
| `export.json` | the version, the repositories, and each file with its number of rows, its checksum and the types of its columns |
| `tables/` | a file for each table on this page, with the rows of all repositories |
| `results/` | the result files of the experiments, and `project-validation.csv` ([what their numbers mean](../components/measurements.md)) |
| `files/` | the folders of the agents' attempts, and the logs of the runs that measured an attempt |

It takes every `analysis.db` in the output folder of the config. Nothing is changed there. While an experiment is going, or
after it was stopped, the command refuses. With `--unfinished` it exports what is there so far.

## How to read it

- **The files are CSV** in UTF-8, with a header. A cell can have several lines, and is then in quotes.
- **`repository`** is the first column of every table: owner, name and commit, as in `owner/name@commit`. **An id is
  only unique together with it.**
- **An empty cell** means that the value isn't known or has no meaning, never 0. In a column that is always known it
  is a text without characters, and the type says so.
- **Yes and no** are 1 and 0. Times are in UTC.
- **Paths** start at the top of the repository. Those to logs and folders start at the top of the export.

The same numbers come out of these tables as out of the databases: `Analysis/` reads an exported folder wherever it
reads databases or result files, and refuses a version that it doesn't know.

## Version

`export.json` has the version in `version`. It goes up when a table or a column goes, gets another name or type, or means
something else. A new table or column doesn't change it, so don't rely on the order of the columns. The result files
have a version of their own, `results_schema_version`.

This is version 1.

## Tables

[projects](#projects), [csharp_projects](#csharp_projects), [files](#files), [objects](#objects), [members](#members), [code_metrics](#code_metrics), [source_test_mappings](#source_test_mappings), [source_test_mapping_trace_steps](#source_test_mapping_trace_steps), [test_smells](#test_smells), [test_assertion_strengths](#test_assertion_strengths), [test_runs](#test_runs), [test_results](#test_results), [coverage_reports](#coverage_reports), [object_coverages](#object_coverages), [member_coverages](#member_coverages), [coverage_gaps](#coverage_gaps), [mutation_testing_reports](#mutation_testing_reports), [mutants](#mutants), [mutant_results](#mutant_results), [experiment_runs](#experiment_runs), [candidate_inventory](#candidate_inventory), [candidate_methods](#candidate_methods), [candidate_baselines](#candidate_baselines), [experiment_matrix_work_items](#experiment_matrix_work_items), [attempts](#attempts), [attempt_steps](#attempt_steps), [attempt_tests](#attempt_tests), [attempt_checks](#attempt_checks)

### projects

The repository at its commit, one row for each database.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `owner` | text, always known | The first part of its name. |
| `repo_name` | text, always known | The second part of its name. |
| `web_url` | text | Its address. |
| `branch` | text | The branch, when the target names one. |
| `last_analyzed_commit` | text | The commit whose code was read. |
| `target_id` | text | The id of the target in the list of targets. |
| `repository_identity` | text | Owner and name as the target has them. |
| `requested_commit` | text | The commit that the target asks for. |
| `resolved_commit` | text | The commit that was checked out. The same as the one before it, or the run stops. |
| `target_manifest_sha256` | text | The checksum of the list of targets. |
| `target_source_sha256` | text | The checksum of the file that the list was made from. |
| `provenance_policy_version` | text | The version of the rules for these. |

### csharp_projects

A C# project.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `file_path` | text, always known | The project file. |
| `is_test_project` | yes or no, always known | Whether it holds tests. |
| `build_targets` | text, always known | All its target frameworks on Linux. |
| `default_build_target` | text, always known | The one that its code was read for. |

### files

A source file, of the repository or added by an attempt.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `csharp_project_id` | integer, always known | Its project. |
| `file_path` | text, always known | Where it is, from the top of the repository. |
| `origin_kind` | text, always known | Who wrote it: `Baseline` is the repository, `LlmAttempt` a model and `ToolAttempt` an agent. |
| `origin_attempt_id` | integer | The attempt that wrote it, in `attempts`. Empty for the repository's own. |

### objects

A class or another type in one file. A partial type has a row for each file.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `file_id` | integer, always known | Its file. |
| `namespace` | text, always known | Its namespace. |
| `name` | text, always known | Its name. |
| `kind` | text, always known | What it is, such as `class` or `record`. |
| `signature` | text, always known | The compiler's id. It is the same in every database. |
| `modifiers` | text, always known | Words such as `public`, as a JSON list. |
| `attributes` | text, always known | Its attributes, as a JSON list. |
| `is_test_object` | yes or no, always known | Whether it holds tests. |
| `test_framework` | text, always known | The framework of its tests. |
| `start_line_number` | integer, always known | Its first line, counted from 0. |
| `end_line_number` | integer, always known | Its last line, counted from 0. |
| `full_string` | text, always known | Its code. |
| `origin_kind` | text, always known | Who wrote it: `Baseline` is the repository, `LlmAttempt` a model and `ToolAttempt` an agent. |
| `origin_attempt_id` | integer | The attempt that wrote it, in `attempts`. Empty for the repository's own. |

### members

A method, property or field, of the repository or in the version that an attempt left it in.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `object_id` | integer, always known | Its type. |
| `name` | text, always known | Its name. |
| `kind` | text, always known | What it is, such as `method` or `property`. |
| `signature` | text, always known | The compiler's id. It is the same in every database. |
| `modifiers` | text, always known | Words such as `public`, as a JSON list. |
| `attributes` | text, always known | Its attributes, as a JSON list. |
| `is_test_member` | yes or no, always known | Whether it is a test. |
| `test_framework` | text, always known | The framework of the test. |
| `is_generated` | yes or no, always known | Whether a tool wrote the code, such as a source generator. |
| `start_line_number` | integer, always known | Its first line, counted from 0. |
| `end_line_number` | integer, always known | Its last line, counted from 0. |
| `content_hash` | text, always known | The checksum of its code. |
| `full_string` | text, always known | Its code. |
| `origin_kind` | text, always known | Who wrote it: `Baseline` is the repository, `LlmAttempt` a model and `ToolAttempt` an agent. |
| `origin_attempt_id` | integer | The attempt that wrote it, in `attempts`. Empty for the repository's own. |

### code_metrics

The code metrics of a type or of a method. Only one of the two ids is set.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `object_id` | integer | The type. |
| `member_id` | integer | The method. |
| `maintainability_index` | integer, always known | From 0 to 100, and more is better. |
| `cyclomatic_complexity` | integer, always known | How many ways lead through the code. |
| `class_coupling` | integer, always known | How many other types it uses. |
| `depth_of_inheritance` | integer, always known | How many types it is derived from. |
| `source_lines_of_code` | integer, always known | Its lines. |
| `executable_lines_of_code` | integer, always known | Its lines that do something. |

### source_test_mappings

A test and a method that it reaches ([links](../components/measurements.md#links-from-tests-to-methods)).

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `source_member_id` | integer, always known | The method. |
| `test_member_id` | integer, always known | The test. |
| `link_kind` | text, always known | How the test reaches it: `Direct`, `Helper` or `Possible`. |
| `access_path_strategy` | text, always known | How the test gets to the method. |
| `path_length` | integer, always known | How many calls are on the way. |
| `stryker_agrees` | yes or no | Whether the test ran one of the method's mutants. Empty when Stryker doesn't say. |
| `mutants_reached` | real | The part of the method's mutants that the test ran, from 0 to 1. Empty like the one before it. |
| `summary` | text, always known | The way in words. |
| `resolver_version` | text, always known | The version of what found the link. |

### source_test_mapping_trace_steps

A call on the way from the test to the method.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `source_test_mapping_id` | integer, always known | The link. |
| `step_index` | integer, always known | The place on the way, from 0. |
| `from_member_id` | integer, always known | Who calls. |
| `to_member_id` | integer, always known | Who is called. |

### test_smells

A smell of a test, or of a whole class: then only `object_id` is set.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `member_id` | integer | The test. |
| `object_id` | integer | The class. |
| `smell_id` | text, always known | The id of the kind of smell. |
| `smell_name` | text, always known | Its name. |
| `message` | text, always known | What was found, in words. |
| `line` | integer | The line in the file, counted from 1. |
| `column` | integer | The column in that line. |
| `containing_type_name` | text, always known | The name of the class. |
| `test_method_name` | text, always known | The name of the test. |

### test_assertion_strengths

The assertions of a test, counted ([assertions](../ASSERTIONS.md)).

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `member_id` | integer | The test. |
| `attempt_test_id` | integer | The same test in `attempt_tests`, when an attempt wrote it. |
| `assertion_count` | integer, always known | How many it has. |
| `assertion_strength` | text, always known | How much the strongest one checks, from `W1` to `S3`. |
| `basis` | text, always known | What the count rests on. |
| `strength_rules` | text, always known | The version of the rules. |

### test_runs

A run of tests.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `run_id` | text, always known | Its name, which the names of its files have too. |
| `run_date` | text, always known | When it ran. |
| `success` | yes or no, always known | Whether every test passed. |
| `coverage` | integer, always known | The line coverage in percent. |
| `mutation_score` | real | The mutation score in percent, over all its reports. Empty when it wasn't measured. |
| `report_role` | text, always known | What it is for: the repository's own tests, the baseline of one method, or an attempt. |
| `rules_version` | text, always known | The versions of the rules that decided about it. |
| `log_path` | text, always known | Its log. Only the logs of runs that measured an attempt are exported, and otherwise this is empty. |

### test_results

A test in such a run. One with several cases has a row for each.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `test_run_id` | integer, always known | The run. |
| `method_id` | integer | The test, in `members`. Empty when it wasn't found in the code. |
| `test_name` | text, always known | The name in the result file. |
| `outcome` | text, always known | How it ended, such as `Passed`. |
| `duration` | text, always known | How long it took, as `hours:minutes:seconds`. |
| `error_message` | text | What it said when it failed. |

### coverage_reports

The coverage of a run ([how it is measured](../components/measurements.md#coverage)).

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `test_run_id` | integer | The run. |
| `run_id` | text, always known | The run's name. |
| `experiment_run_id` | integer | The experiment that it was measured for. |
| `scope_kind` | text, always known | What was measured. |
| `report_role` | text, always known | What it is for, as in `test_runs`. |
| `source_project_id` | integer | The project whose code was measured. Empty for the whole repository. |
| `test_project_id` | integer | The project whose tests ran. Empty for all. |
| `target_framework` | text, always known | The framework that they ran on. |
| `collection_status` | text, always known | How the collection ended. |
| `collection_reason` | text, always known | Why, in words. |
| `successful_collector` | text, always known | The tool that measured it. |
| `has_usable_coverage` | yes or no, always known | Whether its numbers can be used. |
| `line_counts_available` | yes or no, always known | Whether lines were counted. |
| `branch_counts_available` | yes or no, always known | Whether branches were counted. |
| `measurement_policy_version` | text, always known | The version of the rules. Never compare two versions. |
| `raw_object_count` | integer, always known | How many types the report names. |
| `mapped_object_count` | integer, always known | How many of them were found in the code. |
| `raw_member_count` | integer, always known | How many methods the report names. |
| `mapped_member_count` | integer, always known | How many of them were found in the code. |
| `line_rate` | real, always known | The covered part of the lines, from 0 to 1. |
| `branch_rate` | real, always known | The covered part of the branches, from 0 to 1. |
| `lines_covered` | integer, always known | Covered lines. |
| `lines_valid` | integer, always known | All lines that count. |
| `branches_covered` | integer, always known | Covered branches. |
| `branches_valid` | integer, always known | All branches that count. |
| `complexity` | real, always known | The complexity that the tool counted. |
| `version` | text, always known | The version that the report names. |

### object_coverages

The coverage of a type in a report.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `coverage_report_id` | integer, always known | The report. |
| `object_id` | integer | The type. Empty when it wasn't found in the code. |
| `source_ordinal` | integer, always known | Its place in the report. |
| `package_name` | text, always known | The assembly that the report names. |
| `name` | text, always known | The name in the report. |
| `filename` | text, always known | The file that the report names. |
| `attribution_status` | text, always known | Whether the type was found in the code. Only `Mapped` counts. |
| `attribution_reason` | text, always known | Why not. |
| `line_counts_available` | yes or no, always known | Whether lines were counted. |
| `branch_counts_available` | yes or no, always known | Whether branches were counted. |
| `line_rate` | real, always known | The covered part of the lines, from 0 to 1. |
| `branch_rate` | real, always known | The covered part of the branches, from 0 to 1. |
| `lines_covered` | integer, always known | Covered lines. |
| `lines_valid` | integer, always known | All lines that count. |
| `branches_covered` | integer, always known | Covered branches. |
| `branches_valid` | integer, always known | All branches that count. |
| `complexity` | real, always known | The complexity that the tool counted. |

### member_coverages

The coverage of a method in a report.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `coverage_report_id` | integer, always known | The report. |
| `object_coverage_id` | integer | Its type, in `object_coverages`. |
| `member_id` | integer | The method. Empty when it wasn't found in the code. |
| `source_ordinal` | integer, always known | Its place in the type. |
| `name` | text, always known | The name in the report. |
| `signature` | text, always known | The signature in the report. |
| `first_line` | integer | Its first line in the report, counted from 1. |
| `attribution_status` | text, always known | Whether the method was found in the code. Only `Mapped` counts. |
| `attribution_reason` | text, always known | Why not. |
| `line_counts_available` | yes or no, always known | Whether lines were counted. |
| `branch_counts_available` | yes or no, always known | Whether branches were counted. |
| `line_rate` | real, always known | The covered part of the lines, from 0 to 1. |
| `branch_rate` | real, always known | The covered part of the branches, from 0 to 1. |
| `lines_covered` | integer, always known | Covered lines. |
| `lines_valid` | integer, always known | All lines that count. |
| `branches_covered` | integer, always known | Covered branches. |
| `branches_valid` | integer, always known | All branches that count. |
| `complexity` | real, always known | The complexity that the tool counted. |

### coverage_gaps

A line of a method that no test covers, or only in part.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `member_coverage_id` | integer, always known | The method, in `member_coverages`. |
| `line_number` | integer, always known | The line in the file, counted from 1. |
| `gap_kind` | text, always known | Whether the line or only a branch of it is missing. |
| `condition_coverage` | text, always known | How many of its branches are covered, as the report has it. |

### mutation_testing_reports

A mutation report of a run ([what the score counts](../components/measurements.md#mutation-testing)).

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `test_run_id` | integer | The run. |
| `experiment_run_id` | integer | The experiment that it was measured for. |
| `scope_kind` | text, always known | What was mutated. |
| `is_baseline` | yes or no, always known | Whether it was measured without an attempt. |
| `report_role` | text, always known | What it is for, as in `test_runs`. |
| `source_project_id` | integer | The project whose code was mutated. |
| `test_project_id` | integer | The project whose tests ran. |
| `target_framework` | text, always known | The framework that they ran on. |
| `mutation_score` | real, always known | Its score in percent. |
| `ran_all_tests` | yes or no, always known | Whether Stryker went on after the first test that killed a mutant. |

### mutants

A mutant, once for all reports ([how it is known](database.md#mutants)).

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `member_id` | integer | The method it is in. Empty outside of every known method. |
| `file_path` | text, always known | Its file, only when it has no method. |
| `mutator_name` | text, always known | The operator. |
| `original_code` | text, always known | The code before. |
| `replacement` | text, always known | The code after. |
| `start_line` | integer, always known | Its first line, from the first line of the method, which is 0. |
| `start_column` | integer, always known | The column in that line. |
| `end_line` | integer, always known | Its last line, counted in the same way. |
| `end_column` | integer, always known | The column in that line. |
| `origin_kind` | text, always known | Who wrote it: `Baseline` is the repository, `LlmAttempt` a model and `ToolAttempt` an agent. |
| `origin_attempt_id` | integer | The attempt that wrote it, in `attempts`. Empty for the repository's own. |

### mutant_results

What one report says about a mutant.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `mutation_testing_report_id` | integer, always known | The report. |
| `mutant_id` | integer, always known | The mutant. It is the same in every report. |
| `stryker_mutant_id` | text, always known | Stryker's number, which another report can give to another mutant. |
| `status` | text, always known | What became of it: `Killed`, `Survived`, `NoCoverage`, `Timeout`, `CompileError` or `Ignored`. |
| `status_reason` | text, always known | Why, as Stryker says it. |
| `is_static` | yes or no, always known | Whether its code runs only once for all tests. |

### experiment_runs

An experiment on the repository.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `run_uid` | text, always known | Its name, which is the same nowhere else. |
| `experiment_series_id` | text, always known | The series that it belongs to. Repositories of one study share it. |
| `start_time` | text, always known | When it started. |
| `end_time` | text | When it ended. |
| `status` | text, always known | How it ended. |
| `task` | text, always known | What models and agents were asked to do. |
| `candidate_selection_strategy` | text, always known | The order in which methods were chosen. |
| `candidate_limit` | integer, always known | How many could be chosen. |
| `candidate_list` | text, always known | The name of the saved list of what was chosen. |
| `candidate_list_sha256` | text, always known | Its checksum. |
| `target_manifest_sha256` | text, always known | The checksum of the list of targets. |
| `target_source_sha256` | text, always known | The checksum of the file that the list was made from. |
| `workspace_integrity_status` | text, always known | Whether the checkout was as it should be. |
| `provenance_policy_version` | text, always known | The version of the rules for the last three. |
| `rules_version` | text, always known | The versions of all rules. |

### candidate_inventory

A method that an experiment looked at when it chose what to work on ([selections](database.md#selections)).

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `experiment_run_id` | integer | The experiment. Empty for a selection outside of one. |
| `task` | text, always known | What it was looked at for. |
| `subject_kind` | text, always known | What kind of thing it is, such as `Method`. |
| `subject_name` | text | Its name, when it is neither a method nor a test. |
| `source_member_id` | integer | The method. |
| `source_method_name` | text, always known | Its name. |
| `source_method_signature` | text, always known | Its signature. |
| `source_test_mapping_id` | integer | The link to its example. |
| `existing_test_member_id` | integer | The test that serves as its example. |
| `existing_test_method_name` | text, always known | The name of that test. |
| `baseline_test_run_id` | integer | The run that showed the test passing. |
| `initial_coverage` | real | The covered part of its lines, from 0 to 1. Empty when it wasn't measured. |
| `has_coverage_gap` | yes or no | Whether lines of it aren't covered. Empty when it wasn't measured. |
| `has_mutation_gap` | yes or no | Whether a mutant of it survived. Empty when it wasn't measured. |
| `gap_group` | text | The group that it counts in: `Coverage`, `Mutation` or `Untested`. |
| `gap_reason` | text, always known | The gaps in words. |
| `complexity_score` | real, always known | Its complexity. |
| `selection_strategy` | text, always known | The order that it was ranked with. |
| `is_experiment_eligible` | yes or no, always known | Whether it could be chosen. |
| `ineligibility_reason` | text, always known | Why not. |
| `metric_driven_score` | real | Its rank in that order. |
| `metric_selection_reason` | text, always known | What the rank comes from. |
| `test_state` | text, always known | The state of its example. |
| `test_state_reason` | text, always known | Why. |
| `recommended_action` | text, always known | Whether to add to a test class or to make one. |
| `context_evidence_kind` | text, always known | How its example was found. |
| `context_evidence_summary` | text, always known | The same in words. |
| `access_path_strategy` | text, always known | How the example gets to it. |
| `trace_json` | text, always known | The calls from the example to it, as JSON. |

### candidate_methods

What an experiment works on.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `experiment_run_id` | integer, always known | The experiment. |
| `candidate_inventory_id` | integer, always known | Its row in the selection, which has everything else. |

### candidate_baselines

The measurement of a method before any attempt.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `stable_key` | text, always known | What was measured and with what. The same key is measured only once. |
| `experiment_run_id` | integer, always known | The experiment. |
| `candidate_method_id` | integer, always known | What the experiment chose. |
| `member_id` | integer | The method. |
| `test_run_id` | integer | The run. |
| `usable` | yes or no, always known | Whether attempts can be compared with it. |
| `failure_reason` | text, always known | Why not. |

### experiment_matrix_work_items

A method with one model or agent and its settings. Its attempts are one chain.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `experiment_run_id` | integer, always known | The experiment. |
| `candidate_method_id` | integer, always known | What the experiment chose. |
| `member_id` | integer | The method. |
| `stable_key` | text, always known | The method and the settings in one name. It is the same when a run goes on. |
| `status` | text, always known | How far it got. |
| `task` | text, always known | What was asked for. |
| `provider_name` | text, always known | Who runs the model. |
| `model_name` | text, always known | The model that was asked for. |
| `approach` | text, always known | How the prompt is built. |
| `metrics_path` | text, always known | Which measurements the prompt shows. |
| `context_mode` | text, always known | Whether a step sees the ones before it. |
| `budget_mode` | text, always known | How many attempts it has, and when it stops. |
| `ablation_variant_id` | text, always known | Which steps were left out, or for an agent its id in the config. |
| `started_at` | text | When it started. |
| `completed_at` | text | When it ended. |
| `error_message` | text, always known | What stopped it. |

### attempts

One try of a model or an agent ([attempts](database.md#attempts)). One that stopped halfway has no `ended_at` and no result.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `kind` | text, always known | `Model` or `Agent`. |
| `experiment_matrix_work_item_id` | integer | Its item. Empty when the item was started again. |
| `candidate_method_id` | integer, always known | What the experiment chose. |
| `attempt_number` | integer, always known | Its place in the chain, from 1. |
| `parent_attempt_id` | integer | The attempt that it repairs. |
| `baseline_test_run_id` | integer | The run that it is compared with. |
| `test_run_id` | integer | The run that measured it. Empty when it never came that far. |
| `started_at` | text, always known | When it started. |
| `ended_at` | text | When it ended. |
| `generation_seconds` | real | How long the model or agent took. |
| `validation_seconds` | real | How long the measuring took. |
| `total_seconds` | real | Both together. |
| `status` | text, always known | How it ended, with words of its own for models and for agents. |
| `compiled` | yes or no | Whether it compiled. Empty when nothing was built. |
| `passed` | yes or no | Whether every test passed. Empty when none ran. |
| `outcome` | text | What it counts as ([outcome](rules.md#outcome)). |
| `failure_kind` | text | Why it failed ([failure-kind](rules.md#failure-kind)). |
| `failure_stage` | text | How far it got. |
| `failure_category` | text | The reason, more exactly. |
| `failure_summary` | text | The reason in words. |
| `error_message` | text | What the last tool said. |
| `workspace_integrity_status` | text, always known | Whether the checkout was as it should be. |
| `coverage_before` | real | The covered part of the method's lines before, from 0 to 1. |
| `coverage_after` | real | The same after it. |
| `coverage_measurement_status` | text, always known | `Paired` when both can be compared. |
| `mutation_score_before` | real | The mutation score before, in percent. |
| `mutation_score_after` | real | The same after it. |
| `mutation_measurement_status` | text, always known | `Paired` when both can be compared. |
| `measurement_policy_version` | text | The version of the rules for these. |
| `input_tokens` | integer | What it read. Empty when it isn't known. |
| `output_tokens` | integer | What it wrote. |
| `usage_status` | text, always known | Whether the tokens are known. |
| `usage_source` | text | Who counted them. |
| `usage_policy_version` | text | The version of how they are counted. Never add up two versions. |
| `reported_model` | text | The model that the agent's log names. |
| `image_name` | text | The image that the agent ran in. |
| `tool_version` | text | The version of the agent. |
| `exit_code` | integer | The number that the agent ended with. |
| `changed_files_count` | integer | How many files the agent changed. |
| `production_files_changed` | integer | How many of them aren't tests. |
| `test_files_changed` | integer | How many of them are tests. |
| `project_files_changed` | integer | How many of them are project files. |
| `deleted_files_count` | integer | How many files it deleted. |
| `answer` | text | The last answer of a model. |
| `patch_application_outcome` | text | Whether that answer could be put into the test file. |
| `modified_file_path` | text | The test file that it was put into. |
| `modified_file_contents` | text | That file afterwards. |
| `artifact_path` | text | The folder with the agent's prompt, its logs and its patch. |

### attempt_steps

A prompt and its answer, or what an agent did.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `attempt_id` | integer, always known | The attempt. |
| `step_order` | integer, always known | Its place, from 1. |
| `step_name` | text, always known | What it is for. |
| `status` | text, always known | How it ended. |
| `success` | yes or no, always known | Whether it worked. |
| `prompt` | text | The question, or what a tool got. |
| `response` | text | The answer, or what came back. |
| `error_message` | text | What went wrong. |
| `started_at` | text | When it started. Empty for an agent, like the next one. |
| `ended_at` | text | When it ended. |
| `input_tokens` | integer | What it read. |
| `output_tokens` | integer | What it wrote. |
| `usage_status` | text, always known | Whether the tokens are known. |

### attempt_tests

A test that an attempt added or changed.

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `attempt_id` | integer, always known | The attempt. |
| `test_name` | text, always known | Its name. |
| `member_id` | integer | The test, in `members`. Empty when it didn't compile. |
| `source_test_mapping_id` | integer | The link to the method that the attempt is about. Empty when it doesn't reach it. |

### attempt_checks

A condition that a task had for an attempt besides passing tests ([removing a smell](rules.md#smell-outcome)).

| Column | Type | What it says |
|---|---|---|
| `id` | integer, always known | The row's number. |
| `attempt_id` | integer, always known | The attempt. |
| `name` | text, always known | Which condition. |
| `held` | yes or no | Whether it held. Empty when that isn't known. |
| `before_value` | real | The number that it is about, before the attempt. Empty without one, like the next. |
| `after_value` | real | The same with the attempt. |
| `detail` | text, always known | What was lost or is new, or why it isn't known. |

## What isn't exported

The [database](database.md) has more. A new table or column of it has to be added to this page or to this list, or a test
fails.

| | Why not |
|---|---|
| `csharp_solutions` | Nothing in the analysis reads it. |
| `solution_projects` | Nothing in the analysis reads it. |
| `project_references` | Nothing in the analysis reads it. |
| `invocations` | The calls on the way from a test to a method are in `source_test_mapping_trace_steps`. |
| `environment_records` | `project-validation.csv` has them. |
| `test_detection_differences` | Nothing in the analysis reads it. |
| `mutant_tests` | It is by far the largest table, and nothing in the analysis reads it. |
| `candidate_tests` | Nothing in the analysis reads it. |
| `projects`: `directory_path`, `database_path` | A folder of the machine that made the database. |
| `projects`: `content_hash` | The commit says the same. |
| `projects`: `materialized_at_utc` | Nothing in the analysis reads it. |
| `projects`: `created_at` | When the row was written. Other columns say when something happened. |
| `csharp_projects`: `solution_id` | `csharp_solutions` isn't exported. |
| `csharp_projects`: `build_metadata` | It is for building the project. |
| `files`: `using_statements` | They are for prompts. |
| `objects`: `body_start_position`, `body_end_position` | The place in the file's text. The line says enough. |
| `members`: `body_start_position`, `body_end_position` | The place in the file's text. The line says enough. |
| `members`: `test_detection`, `test_detection_reason` | Nothing in the analysis reads it. |
| `source_test_mappings`: `created_at` | When the row was written. Other columns say when something happened. |
| `test_smells`: `analyzed_at_utc`, `created_at` | When the row was written. Other columns say when something happened. |
| `test_assertion_strengths`: `existence_count`, `boolean_count`, `value_count`, `error_count`, `containment_count`, `type_count`, `mock_count`, `snapshot_count`, `unknown_count`, `always_true_count`, `helper_count` | Nothing in the analysis reads it. |
| `test_runs`: `failure_analysis` | Nothing in the analysis reads it. |
| `test_runs`: `created_at` | When the row was written. Other columns say when something happened. |
| `test_results`: `test_project_id`, `test_assembly`, `target_framework`, `test_id`, `result_file`, `repeat_number` | Nothing in the analysis reads it. |
| `coverage_reports`: `collection_metadata_json` | Nothing in the analysis reads it. |
| `coverage_reports`: `timestamp`, `created_at` | When the row was written. Other columns say when something happened. |
| `coverage_gaps`: `hits` | It follows from the kind. |
| `coverage_gaps`: `source_text` | `members` has the code. |
| `mutation_testing_reports`: `schema_version`, `project_root` | Nothing in the analysis reads it. |
| `mutation_testing_reports`: `report_path` | Stryker's own report isn't exported. |
| `mutation_testing_reports`: `created_at` | When the row was written. Other columns say when something happened. |
| `mutants`: `content_hash` | It follows from the other columns. |
| `mutant_results`: `other_tests_reached`, `other_tests_killed` | `mutant_tests` isn't exported. |
| `experiment_runs`: `configuration` | It can name servers and folders, and the items have what differs. |
| `experiment_runs`: `results_file_path` | A folder of the machine that made the database. |
| `experiment_runs`: `materialized_at_utc` | Nothing in the analysis reads it. |
| `candidate_inventory`: `expected_metric_delta`, `metric_guardrail_status` | Nothing in the analysis reads it. |
| `candidate_inventory`: `selection_time` | When the row was written. Other columns say when something happened. |
| `candidate_baselines`: `created_at` | When the row was written. Other columns say when something happened. |
| `experiment_matrix_work_items`: `step_config_json` | Nothing in the analysis reads it. |
| `experiment_matrix_work_items`: `effective_profile_json` | It can name servers. |
| `experiment_matrix_work_items`: `created_at` | When the row was written. Other columns say when something happened. |
| `experiment_matrix_work_items`: `last_heartbeat_at` | It is for going on with a run. |
| `attempts`: `access_path_json` | The selection has the way. |
| `attempts`: `timeout_seconds` | Nothing in the analysis reads it. |
| `attempt_steps`: `skip_reason` | Nothing in the analysis reads it. |
| `attempt_steps`: `usage_source`, `usage_policy_version` | `attempts` has it. |
