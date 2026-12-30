using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TestMap.Migrations
{
    /// <inheritdoc />
    public partial class Version4Layout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "candidate_cohorts",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    cohort_key = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    repository_identity = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    commit_hash = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    objective = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    selection_strategy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    selection_configuration_hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    candidate_limit = table.Column<int>(type: "INTEGER", nullable: false),
                    random_seed = table.Column<int>(type: "INTEGER", nullable: true),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_candidate_cohorts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "csharp_solutions",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    file_path = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_csharp_solutions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "environment_records",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    question = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    value = table.Column<string>(type: "TEXT", nullable: false),
                    source = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    file = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    line = table.Column<int>(type: "INTEGER", nullable: true),
                    reason = table.Column<string>(type: "TEXT", nullable: false),
                    rules_version = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_environment_records", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "projects",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    owner = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    repo_name = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    directory_path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    web_url = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    database_path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    branch = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    last_analyzed_commit = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    content_hash = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    target_id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    repository_identity = table.Column<string>(type: "TEXT", maxLength: 511, nullable: true),
                    requested_commit = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    resolved_commit = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    target_manifest_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    target_source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    provenance_policy_version = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    materialized_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_projects", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "test_runs",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    run_id = table.Column<string>(type: "TEXT", nullable: false),
                    run_date = table.Column<string>(type: "TEXT", nullable: false),
                    success = table.Column<bool>(type: "INTEGER", nullable: false),
                    coverage = table.Column<int>(type: "INTEGER", nullable: false),
                    mutation_score = table.Column<double>(type: "REAL", nullable: true),
                    log_path = table.Column<string>(type: "TEXT", nullable: false),
                    failure_analysis = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    report_role = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "AttemptMeasurement"),
                    rules_version = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "experiment_runs",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    run_uid = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    start_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    end_time = table.Column<DateTime>(type: "TEXT", nullable: true),
                    objective = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    candidate_selection_strategy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    configuration = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    results_file_path = table.Column<string>(type: "TEXT", nullable: false),
                    candidate_limit = table.Column<int>(type: "INTEGER", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    experiment_series_id = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    candidate_cohort_id = table.Column<int>(type: "INTEGER", nullable: true),
                    target_manifest_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    target_source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    materialized_at_utc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    workspace_integrity_status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    provenance_policy_version = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    rules_version = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_experiment_runs", x => x.id);
                    table.ForeignKey(
                        name: "FK_experiment_runs_candidate_cohorts_candidate_cohort_id",
                        column: x => x.candidate_cohort_id,
                        principalTable: "candidate_cohorts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "csharp_projects",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    solution_id = table.Column<int>(type: "INTEGER", nullable: false),
                    file_path = table.Column<string>(type: "TEXT", nullable: false),
                    build_targets = table.Column<string>(type: "TEXT", nullable: false),
                    default_build_target = table.Column<string>(type: "TEXT", nullable: false),
                    build_metadata = table.Column<string>(type: "TEXT", nullable: false),
                    is_test_project = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_csharp_projects", x => x.id);
                    table.ForeignKey(
                        name: "FK_csharp_projects_csharp_solutions_solution_id",
                        column: x => x.solution_id,
                        principalTable: "csharp_solutions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "coverage_reports",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    test_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    run_id = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    collection_status = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "LegacyNotMeasured"),
                    collection_reason = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    successful_collector = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    collection_metadata_json = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    has_usable_coverage = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    line_counts_available = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    branch_counts_available = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    measurement_policy_version = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    raw_object_count = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    mapped_object_count = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    raw_member_count = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    mapped_member_count = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    line_rate = table.Column<double>(type: "REAL", nullable: false),
                    branch_rate = table.Column<double>(type: "REAL", nullable: false),
                    complexity = table.Column<double>(type: "REAL", nullable: false),
                    version = table.Column<string>(type: "TEXT", nullable: false),
                    timestamp = table.Column<long>(type: "INTEGER", nullable: false),
                    lines_covered = table.Column<int>(type: "INTEGER", nullable: false),
                    lines_valid = table.Column<int>(type: "INTEGER", nullable: false),
                    branches_covered = table.Column<int>(type: "INTEGER", nullable: false),
                    branches_valid = table.Column<int>(type: "INTEGER", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    scope_kind = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "Solution"),
                    report_role = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "RepositoryBaseline"),
                    experiment_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    source_project_id = table.Column<int>(type: "INTEGER", nullable: true),
                    test_project_id = table.Column<int>(type: "INTEGER", nullable: true),
                    target_framework = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_coverage_reports", x => x.id);
                    table.ForeignKey(
                        name: "FK_coverage_reports_csharp_projects_source_project_id",
                        column: x => x.source_project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_coverage_reports_csharp_projects_test_project_id",
                        column: x => x.test_project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_coverage_reports_experiment_runs_experiment_run_id",
                        column: x => x.experiment_run_id,
                        principalTable: "experiment_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_coverage_reports_test_runs_test_run_id",
                        column: x => x.test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "files",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    csharp_project_id = table.Column<int>(type: "INTEGER", nullable: false),
                    using_statements = table.Column<string>(type: "TEXT", nullable: false),
                    file_path = table.Column<string>(type: "TEXT", nullable: false),
                    origin_kind = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "Baseline"),
                    origin_attempt_id = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_files", x => x.id);
                    table.ForeignKey(
                        name: "FK_files_csharp_projects_csharp_project_id",
                        column: x => x.csharp_project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mutation_testing_reports",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    test_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    experiment_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    scope_kind = table.Column<string>(type: "TEXT", nullable: false),
                    is_baseline = table.Column<bool>(type: "INTEGER", nullable: false),
                    report_role = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "RepositoryBaseline"),
                    source_project_id = table.Column<int>(type: "INTEGER", nullable: true),
                    test_project_id = table.Column<int>(type: "INTEGER", nullable: true),
                    target_framework = table.Column<string>(type: "TEXT", nullable: false),
                    schema_version = table.Column<string>(type: "TEXT", nullable: false),
                    project_root = table.Column<string>(type: "TEXT", nullable: false),
                    mutation_score = table.Column<double>(type: "REAL", nullable: false),
                    report_path = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mutation_testing_reports", x => x.id);
                    table.ForeignKey(
                        name: "FK_mutation_testing_reports_csharp_projects_source_project_id",
                        column: x => x.source_project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_mutation_testing_reports_csharp_projects_test_project_id",
                        column: x => x.test_project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_mutation_testing_reports_experiment_runs_experiment_run_id",
                        column: x => x.experiment_run_id,
                        principalTable: "experiment_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_mutation_testing_reports_test_runs_test_run_id",
                        column: x => x.test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "project_references",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    project_id = table.Column<int>(type: "INTEGER", nullable: false),
                    referenced_project_id = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_references", x => x.id);
                    table.ForeignKey(
                        name: "FK_project_references_csharp_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_project_references_csharp_projects_referenced_project_id",
                        column: x => x.referenced_project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "solution_projects",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    solution_id = table.Column<int>(type: "INTEGER", nullable: false),
                    project_id = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_solution_projects", x => x.id);
                    table.ForeignKey(
                        name: "FK_solution_projects_csharp_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_solution_projects_csharp_solutions_solution_id",
                        column: x => x.solution_id,
                        principalTable: "csharp_solutions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "objects",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    file_id = table.Column<int>(type: "INTEGER", nullable: false),
                    @namespace = table.Column<string>(name: "namespace", type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    kind = table.Column<string>(type: "TEXT", nullable: false),
                    modifiers = table.Column<string>(type: "TEXT", nullable: false),
                    attributes = table.Column<string>(type: "TEXT", nullable: false),
                    full_string = table.Column<string>(type: "TEXT", nullable: false),
                    is_test_object = table.Column<bool>(type: "INTEGER", nullable: false),
                    test_framework = table.Column<string>(type: "TEXT", nullable: false),
                    start_line_number = table.Column<int>(type: "INTEGER", nullable: false),
                    end_line_number = table.Column<int>(type: "INTEGER", nullable: false),
                    body_start_position = table.Column<int>(type: "INTEGER", nullable: false),
                    body_end_position = table.Column<int>(type: "INTEGER", nullable: false),
                    signature = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    origin_kind = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "Baseline"),
                    origin_attempt_id = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_objects", x => x.id);
                    table.ForeignKey(
                        name: "FK_objects_files_file_id",
                        column: x => x.file_id,
                        principalTable: "files",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "members",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    object_id = table.Column<int>(type: "INTEGER", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    kind = table.Column<string>(type: "TEXT", nullable: false),
                    modifiers = table.Column<string>(type: "TEXT", nullable: false),
                    attributes = table.Column<string>(type: "TEXT", nullable: false),
                    full_string = table.Column<string>(type: "TEXT", nullable: false),
                    is_test_member = table.Column<bool>(type: "INTEGER", nullable: false),
                    test_framework = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    test_detection = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    test_detection_reason = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    is_generated = table.Column<bool>(type: "INTEGER", nullable: false),
                    start_line_number = table.Column<int>(type: "INTEGER", nullable: false),
                    end_line_number = table.Column<int>(type: "INTEGER", nullable: false),
                    body_start_position = table.Column<int>(type: "INTEGER", nullable: false),
                    body_end_position = table.Column<int>(type: "INTEGER", nullable: false),
                    content_hash = table.Column<string>(type: "TEXT", nullable: false),
                    signature = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    origin_kind = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "Baseline"),
                    origin_attempt_id = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_members", x => x.id);
                    table.ForeignKey(
                        name: "FK_members_objects_object_id",
                        column: x => x.object_id,
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "object_coverages",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    object_id = table.Column<int>(type: "INTEGER", nullable: true),
                    coverage_report_id = table.Column<int>(type: "INTEGER", nullable: false),
                    source_ordinal = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: -1),
                    package_name = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    name = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    filename = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    attribution_status = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    attribution_reason = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    line_counts_available = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    branch_counts_available = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    line_rate = table.Column<double>(type: "REAL", nullable: false),
                    branch_rate = table.Column<double>(type: "REAL", nullable: false),
                    lines_covered = table.Column<int>(type: "INTEGER", nullable: false),
                    lines_valid = table.Column<int>(type: "INTEGER", nullable: false),
                    branches_covered = table.Column<int>(type: "INTEGER", nullable: false),
                    branches_valid = table.Column<int>(type: "INTEGER", nullable: false),
                    complexity = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_object_coverages", x => x.id);
                    table.ForeignKey(
                        name: "FK_object_coverages_coverage_reports_coverage_report_id",
                        column: x => x.coverage_report_id,
                        principalTable: "coverage_reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_object_coverages_objects_object_id",
                        column: x => x.object_id,
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "candidate_cohort_members",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    candidate_cohort_id = table.Column<int>(type: "INTEGER", nullable: false),
                    ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    source_member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    source_method_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    source_method_signature = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    source_file_path = table.Column<string>(type: "TEXT", nullable: false),
                    containing_type = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    source_content_hash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    candidate_snapshot_json = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_candidate_cohort_members", x => x.id);
                    table.ForeignKey(
                        name: "FK_candidate_cohort_members_candidate_cohorts_candidate_cohort_id",
                        column: x => x.candidate_cohort_id,
                        principalTable: "candidate_cohorts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_candidate_cohort_members_members_source_member_id",
                        column: x => x.source_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "code_metrics",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    object_id = table.Column<int>(type: "INTEGER", nullable: true),
                    member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    maintainability_index = table.Column<int>(type: "INTEGER", nullable: false),
                    cyclomatic_complexity = table.Column<int>(type: "INTEGER", nullable: false),
                    class_coupling = table.Column<int>(type: "INTEGER", nullable: false),
                    depth_of_inheritance = table.Column<int>(type: "INTEGER", nullable: false),
                    source_lines_of_code = table.Column<int>(type: "INTEGER", nullable: false),
                    executable_lines_of_code = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_code_metrics", x => x.id);
                    table.CheckConstraint("CK_code_metrics_one_link", "(object_id IS NULL) <> (member_id IS NULL)");
                    table.ForeignKey(
                        name: "FK_code_metrics_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_code_metrics_objects_object_id",
                        column: x => x.object_id,
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "invocations",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    invoked_member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    link_kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    full_string = table.Column<string>(type: "TEXT", nullable: false),
                    location = table.Column<string>(type: "TEXT", nullable: false),
                    content_hash = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_invocations", x => x.id);
                    table.ForeignKey(
                        name: "FK_invocations_members_invoked_member_id",
                        column: x => x.invoked_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_invocations_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mutants",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    file_path = table.Column<string>(type: "TEXT", nullable: false),
                    start_line = table.Column<int>(type: "INTEGER", nullable: false),
                    start_column = table.Column<int>(type: "INTEGER", nullable: false),
                    end_line = table.Column<int>(type: "INTEGER", nullable: false),
                    end_column = table.Column<int>(type: "INTEGER", nullable: false),
                    mutator_name = table.Column<string>(type: "TEXT", nullable: false),
                    original_code = table.Column<string>(type: "TEXT", nullable: false),
                    replacement = table.Column<string>(type: "TEXT", nullable: false),
                    content_hash = table.Column<string>(type: "TEXT", nullable: false),
                    origin_kind = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "Baseline"),
                    origin_attempt_id = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mutants", x => x.id);
                    table.ForeignKey(
                        name: "FK_mutants_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "source_test_mappings",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    source_member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    test_member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    link_kind = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    access_path_strategy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    path_length = table.Column<int>(type: "INTEGER", nullable: false),
                    stryker_agrees = table.Column<bool>(type: "INTEGER", nullable: true),
                    mutants_reached = table.Column<double>(type: "REAL", nullable: true),
                    summary = table.Column<string>(type: "TEXT", nullable: false),
                    resolver_version = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_source_test_mappings", x => x.id);
                    table.ForeignKey(
                        name: "FK_source_test_mappings_members_source_member_id",
                        column: x => x.source_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_source_test_mappings_members_test_member_id",
                        column: x => x.test_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "test_detection_differences",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    test_run_id = table.Column<int>(type: "INTEGER", nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    test = table.Column<string>(type: "TEXT", nullable: false),
                    test_project_id = table.Column<int>(type: "INTEGER", nullable: true),
                    test_assembly = table.Column<string>(type: "TEXT", nullable: false),
                    member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    reason = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_detection_differences", x => x.id);
                    table.ForeignKey(
                        name: "FK_test_detection_differences_csharp_projects_test_project_id",
                        column: x => x.test_project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_test_detection_differences_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_test_detection_differences_test_runs_test_run_id",
                        column: x => x.test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "test_results",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    test_run_id = table.Column<int>(type: "INTEGER", nullable: false),
                    method_id = table.Column<int>(type: "INTEGER", nullable: true),
                    test_project_id = table.Column<int>(type: "INTEGER", nullable: true),
                    test_assembly = table.Column<string>(type: "TEXT", nullable: false),
                    target_framework = table.Column<string>(type: "TEXT", nullable: false),
                    test_id = table.Column<string>(type: "TEXT", nullable: false),
                    result_file = table.Column<string>(type: "TEXT", nullable: false),
                    repeat_number = table.Column<int>(type: "INTEGER", nullable: false),
                    test_name = table.Column<string>(type: "TEXT", nullable: false),
                    outcome = table.Column<string>(type: "TEXT", nullable: false),
                    duration = table.Column<TimeSpan>(type: "TEXT", nullable: false),
                    error_message = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_results", x => x.id);
                    table.ForeignKey(
                        name: "FK_test_results_csharp_projects_test_project_id",
                        column: x => x.test_project_id,
                        principalTable: "csharp_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_test_results_members_method_id",
                        column: x => x.method_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_test_results_test_runs_test_run_id",
                        column: x => x.test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "test_smells",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    object_id = table.Column<int>(type: "INTEGER", nullable: true),
                    smell_id = table.Column<string>(type: "TEXT", nullable: false),
                    smell_name = table.Column<string>(type: "TEXT", nullable: false),
                    message = table.Column<string>(type: "TEXT", nullable: false),
                    line = table.Column<int>(type: "INTEGER", nullable: true),
                    column = table.Column<int>(type: "INTEGER", nullable: true),
                    containing_type_name = table.Column<string>(type: "TEXT", nullable: false),
                    test_method_name = table.Column<string>(type: "TEXT", nullable: false),
                    analyzed_at_utc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_smells", x => x.id);
                    table.ForeignKey(
                        name: "FK_test_smells_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_test_smells_objects_object_id",
                        column: x => x.object_id,
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "member_coverages",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    coverage_report_id = table.Column<int>(type: "INTEGER", nullable: false),
                    object_coverage_id = table.Column<int>(type: "INTEGER", nullable: true),
                    source_ordinal = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: -1),
                    name = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    signature = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    attribution_status = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    attribution_reason = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    line_counts_available = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    branch_counts_available = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    line_rate = table.Column<double>(type: "REAL", nullable: false),
                    branch_rate = table.Column<double>(type: "REAL", nullable: false),
                    lines_covered = table.Column<int>(type: "INTEGER", nullable: false),
                    lines_valid = table.Column<int>(type: "INTEGER", nullable: false),
                    first_line = table.Column<int>(type: "INTEGER", nullable: true),
                    branches_covered = table.Column<int>(type: "INTEGER", nullable: false),
                    branches_valid = table.Column<int>(type: "INTEGER", nullable: false),
                    complexity = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_member_coverages", x => x.id);
                    table.ForeignKey(
                        name: "FK_member_coverages_coverage_reports_coverage_report_id",
                        column: x => x.coverage_report_id,
                        principalTable: "coverage_reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_member_coverages_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_member_coverages_object_coverages_object_coverage_id",
                        column: x => x.object_coverage_id,
                        principalTable: "object_coverages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mutant_results",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    mutation_testing_report_id = table.Column<int>(type: "INTEGER", nullable: false),
                    mutant_id = table.Column<int>(type: "INTEGER", nullable: false),
                    stryker_mutant_id = table.Column<string>(type: "TEXT", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    status_reason = table.Column<string>(type: "TEXT", nullable: false),
                    is_static = table.Column<bool>(type: "INTEGER", nullable: false),
                    other_tests_reached = table.Column<int>(type: "INTEGER", nullable: true),
                    other_tests_killed = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mutant_results", x => x.id);
                    table.ForeignKey(
                        name: "FK_mutant_results_mutants_mutant_id",
                        column: x => x.mutant_id,
                        principalTable: "mutants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_mutant_results_mutation_testing_reports_mutation_testing_report_id",
                        column: x => x.mutation_testing_report_id,
                        principalTable: "mutation_testing_reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "candidate_inventory",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    source_member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    source_test_mapping_id = table.Column<int>(type: "INTEGER", nullable: true),
                    existing_test_member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    source_method_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    source_method_signature = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    existing_test_method_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    initial_coverage = table.Column<double>(type: "REAL", nullable: false),
                    complexity_score = table.Column<double>(type: "REAL", nullable: false),
                    selection_strategy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    is_experiment_eligible = table.Column<bool>(type: "INTEGER", nullable: false),
                    ineligibility_reason = table.Column<string>(type: "TEXT", nullable: false),
                    metric_driven_score = table.Column<double>(type: "REAL", nullable: true),
                    expected_metric_delta = table.Column<double>(type: "REAL", nullable: true),
                    metric_guardrail_status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    metric_selection_reason = table.Column<string>(type: "TEXT", nullable: false),
                    test_state = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    recommended_action = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    test_state_reason = table.Column<string>(type: "TEXT", nullable: false),
                    selection_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    baseline_test_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    context_evidence_kind = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    context_evidence_summary = table.Column<string>(type: "TEXT", nullable: false),
                    access_path_strategy = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    trace_json = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_candidate_inventory", x => x.id);
                    table.ForeignKey(
                        name: "FK_candidate_inventory_members_existing_test_member_id",
                        column: x => x.existing_test_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_candidate_inventory_members_source_member_id",
                        column: x => x.source_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_candidate_inventory_source_test_mappings_source_test_mapping_id",
                        column: x => x.source_test_mapping_id,
                        principalTable: "source_test_mappings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_candidate_inventory_test_runs_baseline_test_run_id",
                        column: x => x.baseline_test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "source_test_mapping_trace_steps",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    source_test_mapping_id = table.Column<int>(type: "INTEGER", nullable: false),
                    step_index = table.Column<int>(type: "INTEGER", nullable: false),
                    from_member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    to_member_id = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_source_test_mapping_trace_steps", x => x.id);
                    table.ForeignKey(
                        name: "FK_source_test_mapping_trace_steps_members_from_member_id",
                        column: x => x.from_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_source_test_mapping_trace_steps_members_to_member_id",
                        column: x => x.to_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_source_test_mapping_trace_steps_source_test_mappings_source_test_mapping_id",
                        column: x => x.source_test_mapping_id,
                        principalTable: "source_test_mappings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "coverage_gaps",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_coverage_id = table.Column<int>(type: "INTEGER", nullable: false),
                    line_number = table.Column<int>(type: "INTEGER", nullable: false),
                    hits = table.Column<int>(type: "INTEGER", nullable: false),
                    condition_coverage = table.Column<string>(type: "TEXT", nullable: false),
                    gap_kind = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    source_text = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_coverage_gaps", x => x.id);
                    table.ForeignKey(
                        name: "FK_coverage_gaps_member_coverages_member_coverage_id",
                        column: x => x.member_coverage_id,
                        principalTable: "member_coverages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mutant_tests",
                columns: table => new
                {
                    mutant_result_id = table.Column<int>(type: "INTEGER", nullable: false),
                    test_member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    killed = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mutant_tests", x => new { x.mutant_result_id, x.test_member_id });
                    table.ForeignKey(
                        name: "FK_mutant_tests_members_test_member_id",
                        column: x => x.test_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_mutant_tests_mutant_results_mutant_result_id",
                        column: x => x.mutant_result_id,
                        principalTable: "mutant_results",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "candidate_methods",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    experiment_run_id = table.Column<int>(type: "INTEGER", nullable: false),
                    candidate_cohort_member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    candidate_inventory_id = table.Column<int>(type: "INTEGER", nullable: true),
                    source_member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    existing_test_member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    source_method_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    source_method_signature = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    existing_test_method_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    initial_coverage = table.Column<double>(type: "REAL", nullable: false),
                    metric_driven_score = table.Column<double>(type: "REAL", nullable: true),
                    expected_metric_delta = table.Column<double>(type: "REAL", nullable: true),
                    metric_guardrail_status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    metric_selection_reason = table.Column<string>(type: "TEXT", nullable: false),
                    test_state = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    recommended_action = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    test_state_reason = table.Column<string>(type: "TEXT", nullable: false),
                    selection_time = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_candidate_methods", x => x.id);
                    table.ForeignKey(
                        name: "FK_candidate_methods_candidate_cohort_members_candidate_cohort_member_id",
                        column: x => x.candidate_cohort_member_id,
                        principalTable: "candidate_cohort_members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_candidate_methods_candidate_inventory_candidate_inventory_id",
                        column: x => x.candidate_inventory_id,
                        principalTable: "candidate_inventory",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_candidate_methods_experiment_runs_experiment_run_id",
                        column: x => x.experiment_run_id,
                        principalTable: "experiment_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_candidate_methods_members_existing_test_member_id",
                        column: x => x.existing_test_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_candidate_methods_members_source_member_id",
                        column: x => x.source_member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "candidate_baselines",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    stable_key = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    experiment_run_id = table.Column<int>(type: "INTEGER", nullable: false),
                    candidate_method_id = table.Column<int>(type: "INTEGER", nullable: false),
                    member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    test_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    usable = table.Column<bool>(type: "INTEGER", nullable: false),
                    failure_reason = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_candidate_baselines", x => x.id);
                    table.ForeignKey(
                        name: "FK_candidate_baselines_candidate_methods_candidate_method_id",
                        column: x => x.candidate_method_id,
                        principalTable: "candidate_methods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_candidate_baselines_experiment_runs_experiment_run_id",
                        column: x => x.experiment_run_id,
                        principalTable: "experiment_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_candidate_baselines_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_candidate_baselines_test_runs_test_run_id",
                        column: x => x.test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "experiment_matrix_work_items",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    experiment_run_id = table.Column<int>(type: "INTEGER", nullable: false),
                    candidate_method_id = table.Column<int>(type: "INTEGER", nullable: false),
                    member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    stable_key = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    provider_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    model_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    objective = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    approach = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    metrics_path = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    context_mode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    budget_mode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ablation_variant_id = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    step_config_json = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    started_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    last_heartbeat_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    completed_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    error_message = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_experiment_matrix_work_items", x => x.id);
                    table.ForeignKey(
                        name: "FK_experiment_matrix_work_items_candidate_methods_candidate_method_id",
                        column: x => x.candidate_method_id,
                        principalTable: "candidate_methods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_experiment_matrix_work_items_experiment_runs_experiment_run_id",
                        column: x => x.experiment_run_id,
                        principalTable: "experiment_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_experiment_matrix_work_items_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "generation_attempts",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    candidate_method_id = table.Column<int>(type: "INTEGER", nullable: false),
                    experiment_matrix_work_item_id = table.Column<int>(type: "INTEGER", nullable: true),
                    provider_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    model_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    strategy = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    objective = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    generation_approach = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    metrics_path = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    context_mode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    budget_mode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ablation_variant_id = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    step_config_json = table.Column<string>(type: "TEXT", nullable: false),
                    effective_profile_json = table.Column<string>(type: "TEXT", nullable: false),
                    effective_profile_hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    temperature = table.Column<double>(type: "REAL", nullable: false),
                    attempt_number = table.Column<int>(type: "INTEGER", nullable: false),
                    is_repair_attempt = table.Column<bool>(type: "INTEGER", nullable: false),
                    parent_attempt_id = table.Column<int>(type: "INTEGER", nullable: true),
                    start_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    end_time = table.Column<DateTime>(type: "TEXT", nullable: true),
                    input_tokens = table.Column<int>(type: "INTEGER", nullable: true),
                    output_tokens = table.Column<int>(type: "INTEGER", nullable: true),
                    total_tokens_used = table.Column<int>(type: "INTEGER", nullable: true),
                    usage_status = table.Column<string>(type: "TEXT", nullable: false),
                    usage_source = table.Column<string>(type: "TEXT", nullable: true),
                    usage_policy_version = table.Column<string>(type: "TEXT", nullable: true),
                    generation_duration_seconds = table.Column<double>(type: "REAL", nullable: false),
                    validation_duration_seconds = table.Column<double>(type: "REAL", nullable: false),
                    total_attempt_duration_seconds = table.Column<double>(type: "REAL", nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    failure_kind = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    failure_stage = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    failure_category = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    error_message = table.Column<string>(type: "TEXT", nullable: false),
                    access_path_json = table.Column<string>(type: "TEXT", nullable: false),
                    base_commit = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    workspace_integrity_status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    patch_json = table.Column<string>(type: "TEXT", nullable: true),
                    patch_application_outcome = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    applied_using_count = table.Column<int>(type: "INTEGER", nullable: true),
                    applied_helper_count = table.Column<int>(type: "INTEGER", nullable: true),
                    modified_file_path = table.Column<string>(type: "TEXT", nullable: true),
                    modified_file_contents = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_generation_attempts", x => x.id);
                    table.ForeignKey(
                        name: "FK_generation_attempts_candidate_methods_candidate_method_id",
                        column: x => x.candidate_method_id,
                        principalTable: "candidate_methods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_generation_attempts_experiment_matrix_work_items_experiment_matrix_work_item_id",
                        column: x => x.experiment_matrix_work_item_id,
                        principalTable: "experiment_matrix_work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_generation_attempts_generation_attempts_parent_attempt_id",
                        column: x => x.parent_attempt_id,
                        principalTable: "generation_attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tool_attempts",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    experiment_run_id = table.Column<int>(type: "INTEGER", nullable: false),
                    matrix_work_item_id = table.Column<int>(type: "INTEGER", nullable: true),
                    candidate_method_id = table.Column<int>(type: "INTEGER", nullable: false),
                    attempt_number = table.Column<int>(type: "INTEGER", nullable: false),
                    targeted_baseline_id = table.Column<int>(type: "INTEGER", nullable: true),
                    post_attempt_test_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    coverage_before = table.Column<double>(type: "REAL", nullable: true),
                    coverage_after = table.Column<double>(type: "REAL", nullable: true),
                    coverage_delta = table.Column<double>(type: "REAL", nullable: true),
                    coverage_measurement_status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    mutation_score_before = table.Column<double>(type: "REAL", nullable: true),
                    mutation_score_after = table.Column<double>(type: "REAL", nullable: true),
                    mutation_score_delta = table.Column<double>(type: "REAL", nullable: true),
                    mutation_measurement_status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    impact_measurement_status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    measurement_policy_version = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    effective_profile_hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    tool_id = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    run_status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    validation_outcome = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    observed_outcome = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    image_name = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    image_key = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    base_commit = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    workspace_integrity_status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    workspace_path = table.Column<string>(type: "TEXT", nullable: false),
                    artifact_path = table.Column<string>(type: "TEXT", nullable: false),
                    stdout_log_path = table.Column<string>(type: "TEXT", nullable: false),
                    stderr_log_path = table.Column<string>(type: "TEXT", nullable: false),
                    jsonl_log_path = table.Column<string>(type: "TEXT", nullable: false),
                    started_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    completed_at = table.Column<DateTime>(type: "TEXT", nullable: true),
                    elapsed_seconds = table.Column<double>(type: "REAL", nullable: false),
                    generation_duration_seconds = table.Column<double>(type: "REAL", nullable: false),
                    validation_duration_seconds = table.Column<double>(type: "REAL", nullable: false),
                    total_attempt_duration_seconds = table.Column<double>(type: "REAL", nullable: false),
                    timeout_seconds = table.Column<int>(type: "INTEGER", nullable: false),
                    exit_code = table.Column<int>(type: "INTEGER", nullable: true),
                    tool_version = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    usage_available = table.Column<bool>(type: "INTEGER", nullable: false),
                    usage_source = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    usage_status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    usage_policy_version = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    input_tokens = table.Column<int>(type: "INTEGER", nullable: true),
                    output_tokens = table.Column<int>(type: "INTEGER", nullable: true),
                    estimated_prompt_tokens = table.Column<int>(type: "INTEGER", nullable: true),
                    changed_files_count = table.Column<int>(type: "INTEGER", nullable: false),
                    production_files_changed = table.Column<int>(type: "INTEGER", nullable: false),
                    test_files_changed = table.Column<int>(type: "INTEGER", nullable: false),
                    project_files_changed = table.Column<int>(type: "INTEGER", nullable: false),
                    deleted_files_count = table.Column<int>(type: "INTEGER", nullable: false),
                    notes = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_attempts", x => x.id);
                    table.ForeignKey(
                        name: "FK_tool_attempts_candidate_methods_candidate_method_id",
                        column: x => x.candidate_method_id,
                        principalTable: "candidate_methods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_tool_attempts_experiment_matrix_work_items_matrix_work_item_id",
                        column: x => x.matrix_work_item_id,
                        principalTable: "experiment_matrix_work_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_tool_attempts_experiment_runs_experiment_run_id",
                        column: x => x.experiment_run_id,
                        principalTable: "experiment_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_tool_attempts_test_runs_post_attempt_test_run_id",
                        column: x => x.post_attempt_test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tool_attempts_test_runs_targeted_baseline_id",
                        column: x => x.targeted_baseline_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "generated_test_executions",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    generation_attempt_id = table.Column<int>(type: "INTEGER", nullable: false),
                    test_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    baseline_test_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    generated_test_code = table.Column<string>(type: "TEXT", nullable: false),
                    generated_test_method_name = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    compilation_succeeded = table.Column<bool>(type: "INTEGER", nullable: false),
                    compilation_errors = table.Column<string>(type: "TEXT", nullable: false),
                    test_passed = table.Column<bool>(type: "INTEGER", nullable: false),
                    runtime_errors = table.Column<string>(type: "TEXT", nullable: false),
                    assertion_errors = table.Column<string>(type: "TEXT", nullable: false),
                    execution_time_ms = table.Column<long>(type: "INTEGER", nullable: false),
                    coverage_before = table.Column<double>(type: "REAL", nullable: true),
                    final_coverage = table.Column<double>(type: "REAL", nullable: true),
                    coverage_delta = table.Column<double>(type: "REAL", nullable: true),
                    baseline_mutation_score = table.Column<double>(type: "REAL", nullable: true),
                    mutation_score_after = table.Column<double>(type: "REAL", nullable: true),
                    mutation_score_delta = table.Column<double>(type: "REAL", nullable: true),
                    test_classification = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    structured_errors = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_generated_test_executions", x => x.id);
                    table.ForeignKey(
                        name: "FK_generated_test_executions_generation_attempts_generation_attempt_id",
                        column: x => x.generation_attempt_id,
                        principalTable: "generation_attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_generated_test_executions_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_generated_test_executions_test_runs_baseline_test_run_id",
                        column: x => x.baseline_test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_generated_test_executions_test_runs_test_run_id",
                        column: x => x.test_run_id,
                        principalTable: "test_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "generation_steps",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    generation_attempt_id = table.Column<int>(type: "INTEGER", nullable: false),
                    step_name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    skip_reason = table.Column<string>(type: "TEXT", nullable: false),
                    step_order = table.Column<int>(type: "INTEGER", nullable: false),
                    start_time = table.Column<DateTime>(type: "TEXT", nullable: false),
                    end_time = table.Column<DateTime>(type: "TEXT", nullable: true),
                    prompt = table.Column<string>(type: "TEXT", nullable: false),
                    response = table.Column<string>(type: "TEXT", nullable: false),
                    tokens_used = table.Column<int>(type: "INTEGER", nullable: true),
                    success = table.Column<bool>(type: "INTEGER", nullable: false),
                    error_message = table.Column<string>(type: "TEXT", nullable: false),
                    input_tokens = table.Column<int>(type: "INTEGER", nullable: true),
                    output_tokens = table.Column<int>(type: "INTEGER", nullable: true),
                    usage_status = table.Column<string>(type: "TEXT", nullable: false),
                    usage_source = table.Column<string>(type: "TEXT", nullable: true),
                    usage_policy_version = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_generation_steps", x => x.id);
                    table.ForeignKey(
                        name: "FK_generation_steps_generation_attempts_generation_attempt_id",
                        column: x => x.generation_attempt_id,
                        principalTable: "generation_attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tool_attempt_generated_tests",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    tool_attempt_id = table.Column<int>(type: "INTEGER", nullable: false),
                    member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    mapping_id = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tool_attempt_generated_tests", x => x.id);
                    table.ForeignKey(
                        name: "FK_tool_attempt_generated_tests_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tool_attempt_generated_tests_source_test_mappings_mapping_id",
                        column: x => x.mapping_id,
                        principalTable: "source_test_mappings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_tool_attempt_generated_tests_tool_attempts_tool_attempt_id",
                        column: x => x.tool_attempt_id,
                        principalTable: "tool_attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "test_assertion_strengths",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    generated_test_execution_id = table.Column<int>(type: "INTEGER", nullable: true),
                    assertion_count = table.Column<int>(type: "INTEGER", nullable: false),
                    assertion_strength = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    existence_count = table.Column<int>(type: "INTEGER", nullable: false),
                    boolean_count = table.Column<int>(type: "INTEGER", nullable: false),
                    value_count = table.Column<int>(type: "INTEGER", nullable: false),
                    error_count = table.Column<int>(type: "INTEGER", nullable: false),
                    containment_count = table.Column<int>(type: "INTEGER", nullable: false),
                    type_count = table.Column<int>(type: "INTEGER", nullable: false),
                    mock_count = table.Column<int>(type: "INTEGER", nullable: false),
                    snapshot_count = table.Column<int>(type: "INTEGER", nullable: false),
                    unknown_count = table.Column<int>(type: "INTEGER", nullable: false),
                    always_true_count = table.Column<int>(type: "INTEGER", nullable: false),
                    helper_count = table.Column<int>(type: "INTEGER", nullable: false),
                    basis = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    strength_rules = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_assertion_strengths", x => x.id);
                    table.CheckConstraint("CK_test_assertion_strengths_one_test", "(member_id IS NULL) <> (generated_test_execution_id IS NULL)");
                    table.ForeignKey(
                        name: "FK_test_assertion_strengths_generated_test_executions_generated_test_execution_id",
                        column: x => x.generated_test_execution_id,
                        principalTable: "generated_test_executions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_test_assertion_strengths_members_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_candidate_baselines_candidate_method_id",
                table: "candidate_baselines",
                column: "candidate_method_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_baselines_experiment_run_id",
                table: "candidate_baselines",
                column: "experiment_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_baselines_member_id",
                table: "candidate_baselines",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_baselines_stable_key",
                table: "candidate_baselines",
                column: "stable_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_candidate_baselines_test_run_id",
                table: "candidate_baselines",
                column: "test_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_cohort_members_candidate_cohort_id_ordinal",
                table: "candidate_cohort_members",
                columns: new[] { "candidate_cohort_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_candidate_cohort_members_candidate_cohort_id_source_member_id",
                table: "candidate_cohort_members",
                columns: new[] { "candidate_cohort_id", "source_member_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_candidate_cohort_members_source_member_id",
                table: "candidate_cohort_members",
                column: "source_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_cohorts_cohort_key",
                table: "candidate_cohorts",
                column: "cohort_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_candidate_inventory_baseline_test_run_id",
                table: "candidate_inventory",
                column: "baseline_test_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_inventory_existing_test_member_id",
                table: "candidate_inventory",
                column: "existing_test_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_inventory_selection_strategy_context_evidence_kind",
                table: "candidate_inventory",
                columns: new[] { "selection_strategy", "context_evidence_kind" });

            migrationBuilder.CreateIndex(
                name: "IX_candidate_inventory_selection_strategy_is_experiment_eligible",
                table: "candidate_inventory",
                columns: new[] { "selection_strategy", "is_experiment_eligible" });

            migrationBuilder.CreateIndex(
                name: "IX_candidate_inventory_source_member_id",
                table: "candidate_inventory",
                column: "source_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_inventory_source_test_mapping_id",
                table: "candidate_inventory",
                column: "source_test_mapping_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_methods_candidate_cohort_member_id",
                table: "candidate_methods",
                column: "candidate_cohort_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_methods_candidate_inventory_id",
                table: "candidate_methods",
                column: "candidate_inventory_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_methods_existing_test_member_id",
                table: "candidate_methods",
                column: "existing_test_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_methods_experiment_run_id",
                table: "candidate_methods",
                column: "experiment_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_methods_source_member_id",
                table: "candidate_methods",
                column: "source_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_code_metrics_member_id",
                table: "code_metrics",
                column: "member_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_code_metrics_object_id",
                table: "code_metrics",
                column: "object_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_coverage_gaps_member_coverage_id_line_number_gap_kind",
                table: "coverage_gaps",
                columns: new[] { "member_coverage_id", "line_number", "gap_kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_coverage_reports_experiment_run_id",
                table: "coverage_reports",
                column: "experiment_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_coverage_reports_report_role_scope_kind",
                table: "coverage_reports",
                columns: new[] { "report_role", "scope_kind" });

            migrationBuilder.CreateIndex(
                name: "IX_coverage_reports_run_id",
                table: "coverage_reports",
                column: "run_id",
                unique: true,
                filter: "run_id <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_coverage_reports_source_project_id",
                table: "coverage_reports",
                column: "source_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_coverage_reports_test_project_id",
                table: "coverage_reports",
                column: "test_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_coverage_reports_test_run_id",
                table: "coverage_reports",
                column: "test_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_csharp_projects_file_path",
                table: "csharp_projects",
                column: "file_path",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_csharp_projects_solution_id",
                table: "csharp_projects",
                column: "solution_id");

            migrationBuilder.CreateIndex(
                name: "IX_csharp_solutions_file_path",
                table: "csharp_solutions",
                column: "file_path",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_environment_records_question",
                table: "environment_records",
                column: "question",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_experiment_matrix_work_items_candidate_method_id",
                table: "experiment_matrix_work_items",
                column: "candidate_method_id");

            migrationBuilder.CreateIndex(
                name: "IX_experiment_matrix_work_items_experiment_run_id_status",
                table: "experiment_matrix_work_items",
                columns: new[] { "experiment_run_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_experiment_matrix_work_items_member_id",
                table: "experiment_matrix_work_items",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "IX_experiment_matrix_work_items_stable_key",
                table: "experiment_matrix_work_items",
                column: "stable_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_experiment_runs_candidate_cohort_id",
                table: "experiment_runs",
                column: "candidate_cohort_id");

            migrationBuilder.CreateIndex(
                name: "IX_experiment_runs_experiment_series_id",
                table: "experiment_runs",
                column: "experiment_series_id");

            migrationBuilder.CreateIndex(
                name: "IX_experiment_runs_run_uid",
                table: "experiment_runs",
                column: "run_uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_files_csharp_project_id",
                table: "files",
                column: "csharp_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_files_file_path_baseline",
                table: "files",
                column: "file_path",
                unique: true,
                filter: "origin_kind = 'Baseline'");

            migrationBuilder.CreateIndex(
                name: "IX_files_file_path_origin_kind_origin_attempt_id",
                table: "files",
                columns: new[] { "file_path", "origin_kind", "origin_attempt_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_generated_test_executions_baseline_test_run_id",
                table: "generated_test_executions",
                column: "baseline_test_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_generated_test_executions_generation_attempt_id",
                table: "generated_test_executions",
                column: "generation_attempt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_generated_test_executions_member_id",
                table: "generated_test_executions",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "IX_generated_test_executions_test_run_id",
                table: "generated_test_executions",
                column: "test_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_generation_attempts_candidate_method_id",
                table: "generation_attempts",
                column: "candidate_method_id");

            migrationBuilder.CreateIndex(
                name: "IX_generation_attempts_experiment_matrix_work_item_id_attempt_number",
                table: "generation_attempts",
                columns: new[] { "experiment_matrix_work_item_id", "attempt_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_generation_attempts_parent_attempt_id",
                table: "generation_attempts",
                column: "parent_attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_generation_steps_generation_attempt_id",
                table: "generation_steps",
                column: "generation_attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_invocations_invoked_member_id_member_id",
                table: "invocations",
                columns: new[] { "invoked_member_id", "member_id" });

            migrationBuilder.CreateIndex(
                name: "IX_invocations_member_id_location_invoked_member_id",
                table: "invocations",
                columns: new[] { "member_id", "location", "invoked_member_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_invocations_member_id_location_unknown",
                table: "invocations",
                columns: new[] { "member_id", "location" },
                unique: true,
                filter: "invoked_member_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_member_coverages_coverage_report_id",
                table: "member_coverages",
                column: "coverage_report_id");

            migrationBuilder.CreateIndex(
                name: "IX_member_coverages_member_id_coverage_report_id",
                table: "member_coverages",
                columns: new[] { "member_id", "coverage_report_id" });

            migrationBuilder.CreateIndex(
                name: "IX_member_coverages_object_coverage_id_source_ordinal",
                table: "member_coverages",
                columns: new[] { "object_coverage_id", "source_ordinal" },
                unique: true,
                filter: "object_coverage_id IS NOT NULL AND source_ordinal >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_members_name",
                table: "members",
                column: "name");

            migrationBuilder.CreateIndex(
                name: "IX_members_object_id_signature_baseline",
                table: "members",
                columns: new[] { "object_id", "signature" },
                unique: true,
                filter: "origin_kind = 'Baseline'");

            migrationBuilder.CreateIndex(
                name: "IX_members_object_id_signature_origin_kind_origin_attempt_id",
                table: "members",
                columns: new[] { "object_id", "signature", "origin_kind", "origin_attempt_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_mutant_results_mutant_id_mutation_testing_report_id",
                table: "mutant_results",
                columns: new[] { "mutant_id", "mutation_testing_report_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_mutant_results_mutation_testing_report_id",
                table: "mutant_results",
                column: "mutation_testing_report_id");

            migrationBuilder.CreateIndex(
                name: "IX_mutant_tests_test_member_id",
                table: "mutant_tests",
                column: "test_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_mutants_content_hash",
                table: "mutants",
                column: "content_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_mutants_member_id",
                table: "mutants",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "IX_mutation_testing_reports_experiment_run_id_scope_kind_report_role_source_project_id_test_project_id_target_framework",
                table: "mutation_testing_reports",
                columns: new[] { "experiment_run_id", "scope_kind", "report_role", "source_project_id", "test_project_id", "target_framework" });

            migrationBuilder.CreateIndex(
                name: "IX_mutation_testing_reports_source_project_id",
                table: "mutation_testing_reports",
                column: "source_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_mutation_testing_reports_test_project_id",
                table: "mutation_testing_reports",
                column: "test_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_mutation_testing_reports_test_run_id",
                table: "mutation_testing_reports",
                column: "test_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_object_coverages_coverage_report_id_source_ordinal",
                table: "object_coverages",
                columns: new[] { "coverage_report_id", "source_ordinal" },
                unique: true,
                filter: "source_ordinal >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_object_coverages_object_id",
                table: "object_coverages",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "IX_objects_file_id_signature_baseline",
                table: "objects",
                columns: new[] { "file_id", "signature" },
                unique: true,
                filter: "origin_kind = 'Baseline'");

            migrationBuilder.CreateIndex(
                name: "IX_objects_file_id_signature_origin_kind_origin_attempt_id",
                table: "objects",
                columns: new[] { "file_id", "signature", "origin_kind", "origin_attempt_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_references_project_id_referenced_project_id",
                table: "project_references",
                columns: new[] { "project_id", "referenced_project_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_project_references_referenced_project_id",
                table: "project_references",
                column: "referenced_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_projects_repository_identity_resolved_commit",
                table: "projects",
                columns: new[] { "repository_identity", "resolved_commit" });

            migrationBuilder.CreateIndex(
                name: "IX_projects_target_id",
                table: "projects",
                column: "target_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_solution_projects_project_id",
                table: "solution_projects",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "IX_solution_projects_solution_id_project_id",
                table: "solution_projects",
                columns: new[] { "solution_id", "project_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_source_test_mapping_trace_steps_from_member_id_to_member_id",
                table: "source_test_mapping_trace_steps",
                columns: new[] { "from_member_id", "to_member_id" });

            migrationBuilder.CreateIndex(
                name: "IX_source_test_mapping_trace_steps_source_test_mapping_id_step_index",
                table: "source_test_mapping_trace_steps",
                columns: new[] { "source_test_mapping_id", "step_index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_source_test_mapping_trace_steps_to_member_id",
                table: "source_test_mapping_trace_steps",
                column: "to_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_source_test_mappings_source_member_id_test_member_id",
                table: "source_test_mappings",
                columns: new[] { "source_member_id", "test_member_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_source_test_mappings_test_member_id",
                table: "source_test_mappings",
                column: "test_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_test_assertion_strengths_generated_test_execution_id",
                table: "test_assertion_strengths",
                column: "generated_test_execution_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_assertion_strengths_member_id",
                table: "test_assertion_strengths",
                column: "member_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_detection_differences_member_id",
                table: "test_detection_differences",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "IX_test_detection_differences_test_project_id",
                table: "test_detection_differences",
                column: "test_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_test_detection_differences_test_run_id",
                table: "test_detection_differences",
                column: "test_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_test_results_method_id_test_run_id",
                table: "test_results",
                columns: new[] { "method_id", "test_run_id" });

            migrationBuilder.CreateIndex(
                name: "IX_test_results_test_project_id",
                table: "test_results",
                column: "test_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_test_results_test_run_id_test_assembly_target_framework_test_id_result_file_repeat_number",
                table: "test_results",
                columns: new[] { "test_run_id", "test_assembly", "target_framework", "test_id", "result_file", "repeat_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_runs_run_id",
                table: "test_runs",
                column: "run_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_test_smells_member_id_smell_id_line_column",
                table: "test_smells",
                columns: new[] { "member_id", "smell_id", "line", "column" });

            migrationBuilder.CreateIndex(
                name: "IX_test_smells_object_id",
                table: "test_smells",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "IX_test_smells_smell_id",
                table: "test_smells",
                column: "smell_id");

            migrationBuilder.CreateIndex(
                name: "IX_tool_attempt_generated_tests_mapping_id",
                table: "tool_attempt_generated_tests",
                column: "mapping_id");

            migrationBuilder.CreateIndex(
                name: "IX_tool_attempt_generated_tests_member_id",
                table: "tool_attempt_generated_tests",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "IX_tool_attempt_generated_tests_tool_attempt_id",
                table: "tool_attempt_generated_tests",
                column: "tool_attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_tool_attempts_candidate_method_id",
                table: "tool_attempts",
                column: "candidate_method_id");

            migrationBuilder.CreateIndex(
                name: "IX_tool_attempts_experiment_run_id_tool_id",
                table: "tool_attempts",
                columns: new[] { "experiment_run_id", "tool_id" });

            migrationBuilder.CreateIndex(
                name: "IX_tool_attempts_matrix_work_item_id_attempt_number",
                table: "tool_attempts",
                columns: new[] { "matrix_work_item_id", "attempt_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tool_attempts_post_attempt_test_run_id",
                table: "tool_attempts",
                column: "post_attempt_test_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_tool_attempts_targeted_baseline_id",
                table: "tool_attempts",
                column: "targeted_baseline_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "candidate_baselines");

            migrationBuilder.DropTable(
                name: "code_metrics");

            migrationBuilder.DropTable(
                name: "coverage_gaps");

            migrationBuilder.DropTable(
                name: "environment_records");

            migrationBuilder.DropTable(
                name: "generation_steps");

            migrationBuilder.DropTable(
                name: "invocations");

            migrationBuilder.DropTable(
                name: "mutant_tests");

            migrationBuilder.DropTable(
                name: "project_references");

            migrationBuilder.DropTable(
                name: "projects");

            migrationBuilder.DropTable(
                name: "solution_projects");

            migrationBuilder.DropTable(
                name: "source_test_mapping_trace_steps");

            migrationBuilder.DropTable(
                name: "test_assertion_strengths");

            migrationBuilder.DropTable(
                name: "test_detection_differences");

            migrationBuilder.DropTable(
                name: "test_results");

            migrationBuilder.DropTable(
                name: "test_smells");

            migrationBuilder.DropTable(
                name: "tool_attempt_generated_tests");

            migrationBuilder.DropTable(
                name: "member_coverages");

            migrationBuilder.DropTable(
                name: "mutant_results");

            migrationBuilder.DropTable(
                name: "generated_test_executions");

            migrationBuilder.DropTable(
                name: "tool_attempts");

            migrationBuilder.DropTable(
                name: "object_coverages");

            migrationBuilder.DropTable(
                name: "mutants");

            migrationBuilder.DropTable(
                name: "mutation_testing_reports");

            migrationBuilder.DropTable(
                name: "generation_attempts");

            migrationBuilder.DropTable(
                name: "coverage_reports");

            migrationBuilder.DropTable(
                name: "experiment_matrix_work_items");

            migrationBuilder.DropTable(
                name: "candidate_methods");

            migrationBuilder.DropTable(
                name: "candidate_cohort_members");

            migrationBuilder.DropTable(
                name: "candidate_inventory");

            migrationBuilder.DropTable(
                name: "experiment_runs");

            migrationBuilder.DropTable(
                name: "source_test_mappings");

            migrationBuilder.DropTable(
                name: "test_runs");

            migrationBuilder.DropTable(
                name: "candidate_cohorts");

            migrationBuilder.DropTable(
                name: "members");

            migrationBuilder.DropTable(
                name: "objects");

            migrationBuilder.DropTable(
                name: "files");

            migrationBuilder.DropTable(
                name: "csharp_projects");

            migrationBuilder.DropTable(
                name: "csharp_solutions");
        }
    }
}
