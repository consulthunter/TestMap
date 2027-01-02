namespace TestMap.Experiments.Export;

/// <summary>A column of an exported table.</summary>
/// <param name="Name">The name in the file, and that of the database's column unless <paramref name="From"/> says another.</param>
/// <param name="Text">What it says, for the page about the tables.</param>
/// <param name="From">The SQL that gives the value, when the database has it in another way.</param>
/// <param name="IsFile">It names a file or folder of the export, which is copied with the tables.</param>
public sealed record ExportedColumn(string Name, string Text, string? From = null, bool IsFile = false);

/// <param name="LeftOut">The columns that the database has and the export doesn't, with the reason.</param>
public sealed record ExportedTable(
    string Name, string Text, IReadOnlyList<ExportedColumn> Columns, IReadOnlyDictionary<string, string>? LeftOut = null);

/// <summary>
/// The tables that <c>export tables</c> writes. They are for the analysis, which reads these and never a database: a change of
/// the layout is made up for here, in <see cref="ExportedColumn.From"/>, so that the files stay the same.
/// </summary>
public static class ExportedTables
{
    /// <summary>
    /// Goes up when a table or column goes, gets another name or type, or means something else. The analysis refuses a version
    /// that it doesn't know. Something new doesn't need a new version, because what reads the tables doesn't look at it.
    /// </summary>
    public const int Version = 1;

    /// <summary>The first column of every table. An id is only unique together with it.</summary>
    public const string Repository = "repository";

    private const string Id = "The row's number.";
    private const string Created = "When the row was written. Other columns say when something happened.";

    private const string Machine = "A folder of the machine that made the database.";

    private const string Position = "The place in the file's text. The line says enough.";

    private const string Nobody = "Nothing in the analysis reads it.";

    private static readonly ExportedColumn Key = new("id", Id);

    private static readonly ExportedColumn[] Origin =
    [
        new("origin_kind", "Who wrote it: `Baseline` is the repository, `LlmAttempt` a model and `ToolAttempt` an agent."),
        new("origin_attempt_id", "The attempt that wrote it, in `attempts`. Empty for the repository's own.")
    ];

    public static readonly IReadOnlyList<ExportedTable> All =
    [
        new("projects", "The repository at its commit, one row for each database.",
        [
            Key,
            new("owner", "The first part of its name."),
            new("repo_name", "The second part of its name."),
            new("web_url", "Its address."),
            new("branch", "The branch, when the target names one."),
            new("last_analyzed_commit", "The commit whose code was read."),
            new("target_id", "The id of the target in the list of targets."),
            new("repository_identity", "Owner and name as the target has them."),
            new("requested_commit", "The commit that the target asks for."),
            new("resolved_commit", "The commit that was checked out. The same as the one before it, or the run stops."),
            new("target_manifest_sha256", "The checksum of the list of targets."),
            new("target_source_sha256", "The checksum of the file that the list was made from."),
            new("provenance_policy_version", "The version of the rules for these.")
        ],
        new Dictionary<string, string>
        {
            ["directory_path"] = Machine, ["database_path"] = Machine, ["content_hash"] = "The commit says the same.",
            ["materialized_at_utc"] = Nobody, ["created_at"] = Created
        }),

        new("csharp_projects", "A C# project.",
        [
            Key,
            new("file_path", "The project file."),
            new("is_test_project", "Whether it holds tests."),
            new("build_targets", "All its target frameworks on Linux."),
            new("default_build_target", "The one that its code was read for.")
        ],
        new Dictionary<string, string>
        {
            ["solution_id"] = "`csharp_solutions` isn't exported.", ["build_metadata"] = "It is for building the project."
        }),

        new("files", "A source file, of the repository or added by an attempt.",
        [
            Key,
            new("csharp_project_id", "Its project."),
            new("file_path", "Where it is, from the top of the repository."),
            .. Origin
        ],
        new Dictionary<string, string> { ["using_statements"] = "They are for prompts." }),

        new("objects", "A class or another type in one file. A partial type has a row for each file.",
        [
            Key,
            new("file_id", "Its file."),
            new("namespace", "Its namespace."),
            new("name", "Its name."),
            new("kind", "What it is, such as `class` or `record`."),
            new("signature", "The compiler's id. It is the same in every database."),
            new("modifiers", "Words such as `public`, as a JSON list."),
            new("attributes", "Its attributes, as a JSON list."),
            new("is_test_object", "Whether it holds tests."),
            new("test_framework", "The framework of its tests."),
            new("start_line_number", "Its first line, counted from 0."),
            new("end_line_number", "Its last line, counted from 0."),
            new("full_string", "Its code."),
            .. Origin
        ],
        new Dictionary<string, string> { ["body_start_position"] = Position, ["body_end_position"] = Position }),

        new("members", "A method, property or field, of the repository or in the version that an attempt left it in.",
        [
            Key,
            new("object_id", "Its type."),
            new("name", "Its name."),
            new("kind", "What it is, such as `method` or `property`."),
            new("signature", "The compiler's id. It is the same in every database."),
            new("modifiers", "Words such as `public`, as a JSON list."),
            new("attributes", "Its attributes, as a JSON list."),
            new("is_test_member", "Whether it is a test."),
            new("test_framework", "The framework of the test."),
            new("is_generated", "Whether a tool wrote the code, such as a source generator."),
            new("start_line_number", "Its first line, counted from 0."),
            new("end_line_number", "Its last line, counted from 0."),
            new("content_hash", "The checksum of its code."),
            new("full_string", "Its code."),
            .. Origin
        ],
        new Dictionary<string, string>
        {
            ["body_start_position"] = Position, ["body_end_position"] = Position,
            ["test_detection"] = Nobody, ["test_detection_reason"] = Nobody
        }),

        new("code_metrics", "The code metrics of a type or of a method. Only one of the two ids is set.",
        [
            Key,
            new("object_id", "The type."),
            new("member_id", "The method."),
            new("maintainability_index", "From 0 to 100, and more is better."),
            new("cyclomatic_complexity", "How many ways lead through the code."),
            new("class_coupling", "How many other types it uses."),
            new("depth_of_inheritance", "How many types it is derived from."),
            new("source_lines_of_code", "Its lines."),
            new("executable_lines_of_code", "Its lines that do something.")
        ]),

        new("source_test_mappings", "A test and a method that it reaches ([links](../components/measurements.md#links-from-tests-to-methods)).",
        [
            Key,
            new("source_member_id", "The method."),
            new("test_member_id", "The test."),
            new("link_kind", "How the test reaches it: `Direct`, `Helper` or `Possible`."),
            new("access_path_strategy", "How the test gets to the method."),
            new("path_length", "How many calls are on the way."),
            new("stryker_agrees", "Whether the test ran one of the method's mutants. Empty when Stryker doesn't say."),
            new("mutants_reached", "The part of the method's mutants that the test ran, from 0 to 1. Empty like the one before it."),
            new("summary", "The way in words."),
            new("resolver_version", "The version of what found the link.")
        ],
        new Dictionary<string, string> { ["created_at"] = Created }),

        new("source_test_mapping_trace_steps", "A call on the way from the test to the method.",
        [
            Key,
            new("source_test_mapping_id", "The link."),
            new("step_index", "The place on the way, from 0."),
            new("from_member_id", "Who calls."),
            new("to_member_id", "Who is called.")
        ]),

        new("test_smells", "A smell of a test, or of a whole class: then only `object_id` is set.",
        [
            Key,
            new("member_id", "The test."),
            new("object_id", "The class."),
            new("smell_id", "The id of the kind of smell."),
            new("smell_name", "Its name."),
            new("message", "What was found, in words."),
            new("line", "The line in the file, counted from 1."),
            new("column", "The column in that line."),
            new("containing_type_name", "The name of the class."),
            new("test_method_name", "The name of the test.")
        ],
        new Dictionary<string, string> { ["analyzed_at_utc"] = Created, ["created_at"] = Created }),

        new("test_assertion_strengths", "The assertions of a test, counted ([assertions](../ASSERTIONS.md)).",
        [
            Key,
            new("member_id", "The test."),
            new("attempt_test_id", "The same test in `attempt_tests`, when an attempt wrote it."),
            new("assertion_count", "How many it has."),
            new("assertion_strength", "How much the strongest one checks, from `W1` to `S3`."),
            new("basis", "What the count rests on."),
            new("strength_rules", "The version of the rules.")
        ],
        new[]
        {
            "existence_count", "boolean_count", "value_count", "error_count", "containment_count", "type_count", "mock_count",
            "snapshot_count", "unknown_count", "always_true_count", "helper_count"
        }.ToDictionary(x => x, _ => Nobody)),

        new("test_runs", "A run of tests.",
        [
            Key,
            new("run_id", "Its name, which the names of its files have too."),
            new("run_date", "When it ran."),
            new("success", "Whether every test passed."),
            new("coverage", "The line coverage in percent."),
            new("mutation_score", "The mutation score in percent, over all its reports. Empty when it wasn't measured."),
            new("report_role", "What it is for: the repository's own tests, the baseline of one method, or an attempt."),
            new("rules_version", "The versions of the rules that decided about it."),
            new("log_path", "Its log. Only the logs of runs that measured an attempt are exported, and otherwise this is empty.",
                "CASE WHEN id IN (SELECT test_run_id FROM attempts) THEN log_path END", IsFile: true)
        ],
        new Dictionary<string, string> { ["failure_analysis"] = Nobody, ["created_at"] = Created }),

        new("test_results", "A test in such a run. One with several cases has a row for each.",
        [
            Key,
            new("test_run_id", "The run."),
            new("method_id", "The test, in `members`. Empty when it wasn't found in the code."),
            new("test_name", "The name in the result file."),
            new("outcome", "How it ended, such as `Passed`."),
            new("duration", "How long it took, as `hours:minutes:seconds`."),
            new("error_message", "What it said when it failed.")
        ],
        new Dictionary<string, string>
        {
            ["test_project_id"] = Nobody, ["test_assembly"] = Nobody, ["target_framework"] = Nobody, ["test_id"] = Nobody,
            ["result_file"] = Nobody, ["repeat_number"] = Nobody
        }),

        new("coverage_reports", "The coverage of a run ([how it is measured](../components/measurements.md#coverage)).",
        [
            Key,
            new("test_run_id", "The run."),
            new("run_id", "The run's name."),
            new("experiment_run_id", "The experiment that it was measured for."),
            new("scope_kind", "What was measured."),
            new("report_role", "What it is for, as in `test_runs`."),
            new("source_project_id", "The project whose code was measured. Empty for the whole repository."),
            new("test_project_id", "The project whose tests ran. Empty for all."),
            new("target_framework", "The framework that they ran on."),
            new("collection_status", "How the collection ended."),
            new("collection_reason", "Why, in words."),
            new("successful_collector", "The tool that measured it."),
            new("has_usable_coverage", "Whether its numbers can be used."),
            new("line_counts_available", "Whether lines were counted."),
            new("branch_counts_available", "Whether branches were counted."),
            new("measurement_policy_version", "The version of the rules. Never compare two versions."),
            new("raw_object_count", "How many types the report names."),
            new("mapped_object_count", "How many of them were found in the code."),
            new("raw_member_count", "How many methods the report names."),
            new("mapped_member_count", "How many of them were found in the code."),
            new("line_rate", "The covered part of the lines, from 0 to 1."),
            new("branch_rate", "The covered part of the branches, from 0 to 1."),
            new("lines_covered", "Covered lines."),
            new("lines_valid", "All lines that count."),
            new("branches_covered", "Covered branches."),
            new("branches_valid", "All branches that count."),
            new("complexity", "The complexity that the tool counted."),
            new("version", "The version that the report names.")
        ],
        new Dictionary<string, string>
        {
            ["collection_metadata_json"] = Nobody, ["timestamp"] = Created, ["created_at"] = Created
        }),

        new("object_coverages", "The coverage of a type in a report.",
        [
            Key,
            new("coverage_report_id", "The report."),
            new("object_id", "The type. Empty when it wasn't found in the code."),
            new("source_ordinal", "Its place in the report."),
            new("package_name", "The assembly that the report names."),
            new("name", "The name in the report."),
            new("filename", "The file that the report names."),
            .. Coverage("type")
        ]),

        new("member_coverages", "The coverage of a method in a report.",
        [
            Key,
            new("coverage_report_id", "The report."),
            new("object_coverage_id", "Its type, in `object_coverages`."),
            new("member_id", "The method. Empty when it wasn't found in the code."),
            new("source_ordinal", "Its place in the type."),
            new("name", "The name in the report."),
            new("signature", "The signature in the report."),
            new("first_line", "Its first line in the report, counted from 1."),
            .. Coverage("method")
        ]),

        new("coverage_gaps", "A line of a method that no test covers, or only in part.",
        [
            Key,
            new("member_coverage_id", "The method, in `member_coverages`."),
            new("line_number", "The line in the file, counted from 1."),
            new("gap_kind", "Whether the line or only a branch of it is missing."),
            new("condition_coverage", "How many of its branches are covered, as the report has it.")
        ],
        new Dictionary<string, string> { ["hits"] = "It follows from the kind.", ["source_text"] = "`members` has the code." }),

        new("mutation_testing_reports", "A mutation report of a run ([what the score counts](../components/measurements.md#mutation-testing)).",
        [
            Key,
            new("test_run_id", "The run."),
            new("experiment_run_id", "The experiment that it was measured for."),
            new("scope_kind", "What was mutated."),
            new("is_baseline", "Whether it was measured without an attempt."),
            new("report_role", "What it is for, as in `test_runs`."),
            new("source_project_id", "The project whose code was mutated."),
            new("test_project_id", "The project whose tests ran."),
            new("target_framework", "The framework that they ran on."),
            new("mutation_score", "Its score in percent."),
            new("ran_all_tests", "Whether Stryker went on after the first test that killed a mutant.")
        ],
        new Dictionary<string, string>
        {
            ["schema_version"] = Nobody, ["project_root"] = Nobody, ["report_path"] = "Stryker's own report isn't exported.",
            ["created_at"] = Created
        }),

        new("mutants", "A mutant, once for all reports ([how it is known](database.md#mutants)).",
        [
            Key,
            new("member_id", "The method it is in. Empty outside of every known method."),
            new("file_path", "Its file, only when it has no method."),
            new("mutator_name", "The operator."),
            new("original_code", "The code before."),
            new("replacement", "The code after."),
            new("start_line", "Its first line, from the first line of the method, which is 0."),
            new("start_column", "The column in that line."),
            new("end_line", "Its last line, counted in the same way."),
            new("end_column", "The column in that line."),
            .. Origin
        ],
        new Dictionary<string, string> { ["content_hash"] = "It follows from the other columns." }),

        new("mutant_results", "What one report says about a mutant.",
        [
            Key,
            new("mutation_testing_report_id", "The report."),
            new("mutant_id", "The mutant. It is the same in every report."),
            new("stryker_mutant_id", "Stryker's number, which another report can give to another mutant."),
            new("status", "What became of it: `Killed`, `Survived`, `NoCoverage`, `Timeout`, `CompileError` or `Ignored`."),
            new("status_reason", "Why, as Stryker says it."),
            new("is_static", "Whether its code runs only once for all tests.")
        ],
        new Dictionary<string, string>
        {
            ["other_tests_reached"] = "`mutant_tests` isn't exported.", ["other_tests_killed"] = "`mutant_tests` isn't exported."
        }),

        new("experiment_runs", "An experiment on the repository.",
        [
            Key,
            new("run_uid", "Its name, which is the same nowhere else."),
            new("experiment_series_id", "The series that it belongs to. Repositories of one study share it."),
            new("start_time", "When it started."),
            new("end_time", "When it ended."),
            new("status", "How it ended."),
            new("task", "What models and agents were asked to do."),
            new("candidate_selection_strategy", "The order in which methods were chosen."),
            new("candidate_limit", "How many could be chosen."),
            new("candidate_list", "The name of the saved list of what was chosen."),
            new("candidate_list_sha256", "Its checksum."),
            new("target_manifest_sha256", "The checksum of the list of targets."),
            new("target_source_sha256", "The checksum of the file that the list was made from."),
            new("workspace_integrity_status", "Whether the checkout was as it should be."),
            new("provenance_policy_version", "The version of the rules for the last three."),
            new("rules_version", "The versions of all rules.")
        ],
        new Dictionary<string, string>
        {
            ["configuration"] = "It can name servers and folders, and the items have what differs.", ["results_file_path"] = Machine,
            ["materialized_at_utc"] = Nobody
        }),

        new("candidate_inventory", "A method that an experiment looked at when it chose what to work on ([selections](database.md#selections)).",
        [
            Key,
            new("experiment_run_id", "The experiment. Empty for a selection outside of one."),
            new("task", "What it was looked at for."),
            new("subject_kind", "What kind of thing it is, such as `Method`."),
            new("subject_name", "Its name, when it is neither a method nor a test."),
            new("source_member_id", "The method."),
            new("source_method_name", "Its name."),
            new("source_method_signature", "Its signature."),
            new("source_test_mapping_id", "The link to its example."),
            new("existing_test_member_id", "The test that serves as its example."),
            new("existing_test_method_name", "The name of that test."),
            new("baseline_test_run_id", "The run that showed the test passing."),
            new("initial_coverage", "The covered part of its lines, from 0 to 1. Empty when it wasn't measured."),
            new("has_coverage_gap", "Whether lines of it aren't covered. Empty when it wasn't measured."),
            new("has_mutation_gap", "Whether a mutant of it survived. Empty when it wasn't measured."),
            new("gap_group", "The group that it counts in: `Coverage`, `Mutation` or `Untested`."),
            new("gap_reason", "The gaps in words."),
            new("complexity_score", "Its complexity."),
            new("selection_strategy", "The order that it was ranked with."),
            new("is_experiment_eligible", "Whether it could be chosen."),
            new("ineligibility_reason", "Why not."),
            new("metric_driven_score", "Its rank in that order."),
            new("metric_selection_reason", "What the rank comes from."),
            new("test_state", "The state of its example."),
            new("test_state_reason", "Why."),
            new("recommended_action", "Whether to add to a test class or to make one."),
            new("context_evidence_kind", "How its example was found."),
            new("context_evidence_summary", "The same in words."),
            new("access_path_strategy", "How the example gets to it."),
            new("trace_json", "The calls from the example to it, as JSON.")
        ],
        new Dictionary<string, string>
        {
            ["expected_metric_delta"] = Nobody, ["metric_guardrail_status"] = Nobody, ["selection_time"] = Created
        }),

        new("candidate_methods", "What an experiment works on.",
        [
            Key,
            new("experiment_run_id", "The experiment."),
            new("candidate_inventory_id", "Its row in the selection, which has everything else.")
        ]),

        new("candidate_baselines", "The measurement of a method before any attempt.",
        [
            Key,
            new("stable_key", "What was measured and with what. The same key is measured only once."),
            new("experiment_run_id", "The experiment."),
            new("candidate_method_id", "What the experiment chose."),
            new("member_id", "The method."),
            new("test_run_id", "The run."),
            new("usable", "Whether attempts can be compared with it."),
            new("failure_reason", "Why not.")
        ],
        new Dictionary<string, string> { ["created_at"] = Created }),

        new("experiment_matrix_work_items", "A method with one model or agent and its settings. Its attempts are one chain.",
        [
            Key,
            new("experiment_run_id", "The experiment."),
            new("candidate_method_id", "What the experiment chose."),
            new("member_id", "The method."),
            new("stable_key", "The method and the settings in one name. It is the same when a run goes on."),
            new("status", "How far it got."),
            new("task", "What was asked for."),
            new("provider_name", "Who runs the model."),
            new("model_name", "The model that was asked for."),
            new("approach", "How the prompt is built."),
            new("metrics_path", "Which measurements the prompt shows."),
            new("context_mode", "Whether a step sees the ones before it."),
            new("budget_mode", "How many attempts it has, and when it stops."),
            new("ablation_variant_id", "Which steps were left out, or for an agent its id in the config."),
            new("started_at", "When it started."),
            new("completed_at", "When it ended."),
            new("error_message", "What stopped it.")
        ],
        new Dictionary<string, string>
        {
            ["step_config_json"] = Nobody, ["effective_profile_json"] = "It can name servers.",
            ["created_at"] = Created, ["last_heartbeat_at"] = "It is for going on with a run."
        }),

        new("attempts", "One try of a model or an agent ([attempts](database.md#attempts)). One that stopped halfway has no `ended_at` and no result.",
        [
            Key,
            new("kind", "`Model` or `Agent`."),
            new("experiment_matrix_work_item_id", "Its item. Empty when the item was started again."),
            new("candidate_method_id", "What the experiment chose."),
            new("attempt_number", "Its place in the chain, from 1."),
            new("parent_attempt_id", "The attempt that it repairs."),
            new("baseline_test_run_id", "The run that it is compared with."),
            new("test_run_id", "The run that measured it. Empty when it never came that far."),
            new("started_at", "When it started."),
            new("ended_at", "When it ended."),
            new("generation_seconds", "How long the model or agent took."),
            new("validation_seconds", "How long the measuring took."),
            new("total_seconds", "Both together."),
            new("status", "How it ended, with words of its own for models and for agents."),
            new("compiled", "Whether it compiled. Empty when nothing was built."),
            new("passed", "Whether every test passed. Empty when none ran."),
            new("outcome", "What it counts as ([outcome](rules.md#outcome))."),
            new("failure_kind", "Why it failed ([failure-kind](rules.md#failure-kind))."),
            new("failure_stage", "How far it got."),
            new("failure_category", "The reason, more exactly."),
            new("failure_summary", "The reason in words."),
            new("error_message", "What the last tool said."),
            new("workspace_integrity_status", "Whether the checkout was as it should be."),
            new("coverage_before", "The covered part of the method's lines before, from 0 to 1."),
            new("coverage_after", "The same after it."),
            new("coverage_measurement_status", "`Paired` when both can be compared."),
            new("mutation_score_before", "The mutation score before, in percent."),
            new("mutation_score_after", "The same after it."),
            new("mutation_measurement_status", "`Paired` when both can be compared."),
            new("measurement_policy_version", "The version of the rules for these."),
            new("input_tokens", "What it read. Empty when it isn't known."),
            new("output_tokens", "What it wrote."),
            new("usage_status", "Whether the tokens are known."),
            new("usage_source", "Who counted them."),
            new("usage_policy_version", "The version of how they are counted. Never add up two versions."),
            new("reported_model", "The model that the agent's log names."),
            new("image_name", "The image that the agent ran in."),
            new("tool_version", "The version of the agent."),
            new("exit_code", "The number that the agent ended with."),
            new("changed_files_count", "How many files the agent changed."),
            new("production_files_changed", "How many of them aren't tests."),
            new("test_files_changed", "How many of them are tests."),
            new("project_files_changed", "How many of them are project files."),
            new("deleted_files_count", "How many files it deleted."),
            new("answer", "The last answer of a model."),
            new("patch_application_outcome", "Whether that answer could be put into the test file."),
            new("modified_file_path", "The test file that it was put into."),
            new("modified_file_contents", "That file afterwards."),
            new("artifact_path", "The folder with the agent's prompt, its logs and its patch.", IsFile: true)
        ],
        new Dictionary<string, string> { ["access_path_json"] = "The selection has the way.", ["timeout_seconds"] = Nobody }),

        new("attempt_steps", "A prompt and its answer, or what an agent did.",
        [
            Key,
            new("attempt_id", "The attempt."),
            new("step_order", "Its place, from 1."),
            new("step_name", "What it is for."),
            new("status", "How it ended."),
            new("success", "Whether it worked."),
            new("prompt", "The question, or what a tool got."),
            new("response", "The answer, or what came back."),
            new("error_message", "What went wrong."),
            new("started_at", "When it started. Empty for an agent, like the next one."),
            new("ended_at", "When it ended."),
            new("input_tokens", "What it read."),
            new("output_tokens", "What it wrote."),
            new("usage_status", "Whether the tokens are known.")
        ],
        new Dictionary<string, string>
        {
            ["skip_reason"] = Nobody, ["usage_source"] = "`attempts` has it.", ["usage_policy_version"] = "`attempts` has it."
        }),

        new("attempt_tests", "A test that an attempt added or changed.",
        [
            Key,
            new("attempt_id", "The attempt."),
            new("test_name", "Its name."),
            new("member_id", "The test, in `members`. Empty when it didn't compile."),
            new("source_test_mapping_id", "The link to the method that the attempt is about. Empty when it doesn't reach it.")
        ]),

        new("attempt_checks", "A condition that a task had for an attempt besides passing tests ([removing a smell](rules.md#smell-outcome)).",
        [
            Key,
            new("attempt_id", "The attempt."),
            new("name", "Which condition."),
            new("held", "Whether it held. Empty when that isn't known."),
            new("before_value", "The number that it is about, before the attempt. Empty without one, like the next."),
            new("after_value", "The same with the attempt."),
            new("detail", "What was lost or is new, or why it isn't known.")
        ])
    ];

    /// <summary>The tables of a database that aren't exported, with the reason. A new one belongs here or in <see cref="All"/>.</summary>
    public static readonly IReadOnlyDictionary<string, string> LeftOut = new Dictionary<string, string>
    {
        ["csharp_solutions"] = Nobody,
        ["solution_projects"] = Nobody,
        ["project_references"] = Nobody,
        ["invocations"] = "The calls on the way from a test to a method are in `source_test_mapping_trace_steps`.",
        ["environment_records"] = "`project-validation.csv` has them.",
        ["test_detection_differences"] = Nobody,
        ["mutant_tests"] = "It is by far the largest table, and nothing in the analysis reads it.",
        ["candidate_tests"] = Nobody
    };

    private static ExportedColumn[] Coverage(string what) =>
    [
        new("attribution_status", $"Whether the {what} was found in the code. Only `Mapped` counts."),
        new("attribution_reason", "Why not."),
        new("line_counts_available", "Whether lines were counted."),
        new("branch_counts_available", "Whether branches were counted."),
        new("line_rate", "The covered part of the lines, from 0 to 1."),
        new("branch_rate", "The covered part of the branches, from 0 to 1."),
        new("lines_covered", "Covered lines."),
        new("lines_valid", "All lines that count."),
        new("branches_covered", "Covered branches."),
        new("branches_valid", "All branches that count."),
        new("complexity", "The complexity that the tool counted.")
    ];
}
