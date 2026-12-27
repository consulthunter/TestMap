using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TestMap.Migrations
{
    /// <inheritdoc />
    public partial class RemoveRiskAndFlakyScoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "candidate_method_risk_scores");

            migrationBuilder.DropTable(
                name: "flaky_test_rerun_results");

            migrationBuilder.DropTable(
                name: "flaky_test_scores");

            migrationBuilder.DropColumn(
                name: "risk_score",
                table: "candidate_inventory");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "risk_score",
                table: "candidate_inventory",
                type: "REAL",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "candidate_method_risk_scores",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    candidate_method_id = table.Column<int>(type: "INTEGER", nullable: true),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    factor_scores = table.Column<string>(type: "TEXT", nullable: false),
                    member_id = table.Column<int>(type: "INTEGER", nullable: false),
                    risk_score = table.Column<double>(type: "REAL", nullable: false),
                    selection_reason = table.Column<string>(type: "TEXT", nullable: false),
                    weights = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_candidate_method_risk_scores", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "flaky_test_rerun_results",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    attempt_number = table.Column<int>(type: "INTEGER", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    duration_ms = table.Column<double>(type: "REAL", nullable: false),
                    error_message = table.Column<string>(type: "TEXT", nullable: true),
                    outcome = table.Column<string>(type: "TEXT", nullable: false),
                    run_id = table.Column<string>(type: "TEXT", nullable: false),
                    test_result_id = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_flaky_test_rerun_results", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "flaky_test_scores",
                columns: table => new
                {
                    id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    classification = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<DateTime>(type: "TEXT", nullable: false),
                    evidence = table.Column<string>(type: "TEXT", nullable: false),
                    factor_scores = table.Column<string>(type: "TEXT", nullable: false),
                    file_path = table.Column<string>(type: "TEXT", nullable: false),
                    flakiness_score = table.Column<double>(type: "REAL", nullable: false),
                    run_id = table.Column<string>(type: "TEXT", nullable: false),
                    test_member_id = table.Column<int>(type: "INTEGER", nullable: true),
                    test_name = table.Column<string>(type: "TEXT", nullable: false),
                    weights = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_flaky_test_scores", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_candidate_method_risk_scores_candidate_method_id",
                table: "candidate_method_risk_scores",
                column: "candidate_method_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_method_risk_scores_member_id",
                table: "candidate_method_risk_scores",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "IX_flaky_test_rerun_results_run_id",
                table: "flaky_test_rerun_results",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "IX_flaky_test_rerun_results_test_result_id",
                table: "flaky_test_rerun_results",
                column: "test_result_id");

            migrationBuilder.CreateIndex(
                name: "IX_flaky_test_scores_run_id",
                table: "flaky_test_scores",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "IX_flaky_test_scores_test_member_id",
                table: "flaky_test_scores",
                column: "test_member_id");

            migrationBuilder.CreateIndex(
                name: "IX_flaky_test_scores_test_name_file_path",
                table: "flaky_test_scores",
                columns: new[] { "test_name", "file_path" });
        }
    }
}
