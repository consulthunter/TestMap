using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TestMap.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceRuleAuditWithEnvironmentRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rule_decisions");

            migrationBuilder.DropTable(
                name: "rule_definitions");

            migrationBuilder.DropColumn(
                name: "rule_decision_snapshot_json",
                table: "generation_steps");

            migrationBuilder.DropColumn(
                name: "acceptance_reason",
                table: "generated_test_executions");

            migrationBuilder.DropColumn(
                name: "accepted",
                table: "generated_test_executions");

            migrationBuilder.DropColumn(
                name: "classification_rule_decision_snapshot_json",
                table: "generated_test_executions");

            migrationBuilder.DropColumn(
                name: "rule_decision_snapshot_json",
                table: "generation_attempts");

            migrationBuilder.AddColumn<string>(
                name: "access_path_json",
                table: "generation_attempts",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.DropColumn(
                name: "validation_rule_decision_snapshot_json",
                table: "generated_test_executions");

            migrationBuilder.AddColumn<string>(
                name: "classification_reason",
                table: "generated_test_executions",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "rules_version",
                table: "test_runs",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "rules_version",
                table: "experiment_runs",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "environment_records",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    project_id = table.Column<int>(type: "INTEGER", nullable: false),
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
                    table.ForeignKey(
                        name: "FK_environment_records_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_environment_records_project_id_question",
                table: "environment_records",
                columns: new[] { "project_id", "question" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "environment_records");

            migrationBuilder.DropColumn(
                name: "rules_version",
                table: "test_runs");

            migrationBuilder.DropColumn(
                name: "rules_version",
                table: "experiment_runs");

            migrationBuilder.DropColumn(
                name: "access_path_json",
                table: "generation_attempts");

            migrationBuilder.AddColumn<string>(
                name: "rule_decision_snapshot_json",
                table: "generation_attempts",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.DropColumn(
                name: "classification_reason",
                table: "generated_test_executions");

            migrationBuilder.AddColumn<string>(
                name: "validation_rule_decision_snapshot_json",
                table: "generated_test_executions",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "rule_decision_snapshot_json",
                table: "generation_steps",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "acceptance_reason",
                table: "generated_test_executions",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "accepted",
                table: "generated_test_executions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "classification_rule_decision_snapshot_json",
                table: "generated_test_executions",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "rule_decisions",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    candidate_method_id = table.Column<int>(type: "INTEGER", nullable: true),
                    experiment_run_id = table.Column<int>(type: "INTEGER", nullable: true),
                    generated_test_execution_id = table.Column<int>(type: "INTEGER", nullable: true),
                    generation_attempt_id = table.Column<int>(type: "INTEGER", nullable: true),
                    csharp_project_id = table.Column<int>(type: "INTEGER", nullable: true),
                    confidence = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    decision_kind = table.Column<string>(type: "TEXT", nullable: false),
                    evidence = table.Column<string>(type: "TEXT", nullable: false),
                    notes = table.Column<string>(type: "TEXT", nullable: false),
                    project_id = table.Column<int>(type: "INTEGER", nullable: false),
                    rule_id = table.Column<string>(type: "TEXT", nullable: false),
                    rule_version = table.Column<string>(type: "TEXT", nullable: false),
                    scope_id = table.Column<string>(type: "TEXT", nullable: false),
                    scope_kind = table.Column<string>(type: "TEXT", nullable: false),
                    value = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rule_decisions", x => x.id);
                    table.ForeignKey(
                        name: "FK_rule_decisions_candidate_methods_candidate_method_id",
                        column: x => x.candidate_method_id,
                        principalTable: "candidate_methods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_rule_decisions_experiment_runs_experiment_run_id",
                        column: x => x.experiment_run_id,
                        principalTable: "experiment_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_rule_decisions_generated_test_executions_generated_test_execution_id",
                        column: x => x.generated_test_execution_id,
                        principalTable: "generated_test_executions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_rule_decisions_generation_attempts_generation_attempt_id",
                        column: x => x.generation_attempt_id,
                        principalTable: "generation_attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "rule_definitions",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    category = table.Column<string>(type: "TEXT", nullable: false),
                    description = table.Column<string>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    rule_id = table.Column<string>(type: "TEXT", nullable: false),
                    rule_version = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rule_definitions", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rule_decisions_candidate_method_id",
                table: "rule_decisions",
                column: "candidate_method_id");

            migrationBuilder.CreateIndex(
                name: "IX_rule_decisions_csharp_project_id",
                table: "rule_decisions",
                column: "csharp_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_rule_decisions_experiment_run_id",
                table: "rule_decisions",
                column: "experiment_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_rule_decisions_generated_test_execution_id",
                table: "rule_decisions",
                column: "generated_test_execution_id");

            migrationBuilder.CreateIndex(
                name: "IX_rule_decisions_generation_attempt_id",
                table: "rule_decisions",
                column: "generation_attempt_id");

            migrationBuilder.CreateIndex(
                name: "IX_rule_decisions_project_id",
                table: "rule_decisions",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "IX_rule_decisions_rule_id_rule_version",
                table: "rule_decisions",
                columns: new[] { "rule_id", "rule_version" });

            migrationBuilder.CreateIndex(
                name: "IX_rule_decisions_scope_kind_scope_id",
                table: "rule_decisions",
                columns: new[] { "scope_kind", "scope_id" });

            migrationBuilder.CreateIndex(
                name: "IX_rule_definitions_category",
                table: "rule_definitions",
                column: "category");

            migrationBuilder.CreateIndex(
                name: "IX_rule_definitions_rule_id_rule_version",
                table: "rule_definitions",
                columns: new[] { "rule_id", "rule_version" },
                unique: true);
        }
    }
}
