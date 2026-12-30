using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TestMap.Migrations
{
    /// <inheritdoc />
    public partial class LookupIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_tool_attempts_experiment_run_id",
                table: "tool_attempts");

            migrationBuilder.DropIndex(
                name: "IX_test_smells_project_id",
                table: "test_smells");

            migrationBuilder.DropIndex(
                name: "IX_source_test_mappings_project_id",
                table: "source_test_mappings");

            migrationBuilder.DropIndex(
                name: "IX_source_test_mapping_trace_steps_source_test_mapping_id",
                table: "source_test_mapping_trace_steps");

            migrationBuilder.DropIndex(
                name: "IX_candidate_inventory_project_id",
                table: "candidate_inventory");

            migrationBuilder.DropIndex(
                name: "IX_candidate_inventory_project_id_selection_strategy",
                table: "candidate_inventory");

            migrationBuilder.CreateIndex(
                name: "IX_test_results_method_id_test_run_id",
                table: "test_results",
                columns: new[] { "method_id", "test_run_id" });

            migrationBuilder.CreateIndex(
                name: "IX_objects_file_id",
                table: "objects",
                column: "file_id");

            migrationBuilder.CreateIndex(
                name: "IX_mutants_member_id_mutation_testing_report_id",
                table: "mutants",
                columns: new[] { "member_id", "mutation_testing_report_id" });

            migrationBuilder.CreateIndex(
                name: "IX_members_name",
                table: "members",
                column: "name");

            migrationBuilder.CreateIndex(
                name: "IX_member_coverages_coverage_report_id",
                table: "member_coverages",
                column: "coverage_report_id");

            migrationBuilder.CreateIndex(
                name: "IX_member_coverages_member_id_coverage_report_id",
                table: "member_coverages",
                columns: new[] { "member_id", "coverage_report_id" });

            migrationBuilder.CreateIndex(
                name: "IX_invocations_invoked_member_id_member_id",
                table: "invocations",
                columns: new[] { "invoked_member_id", "member_id" });

            migrationBuilder.CreateIndex(
                name: "IX_invocations_member_id",
                table: "invocations",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "IX_files_csharp_project_id",
                table: "files",
                column: "csharp_project_id");

            migrationBuilder.CreateIndex(
                name: "IX_coverage_gaps_member_id_coverage_report_id",
                table: "coverage_gaps",
                columns: new[] { "member_id", "coverage_report_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_test_results_method_id_test_run_id",
                table: "test_results");

            migrationBuilder.DropIndex(
                name: "IX_objects_file_id",
                table: "objects");

            migrationBuilder.DropIndex(
                name: "IX_mutants_member_id_mutation_testing_report_id",
                table: "mutants");

            migrationBuilder.DropIndex(
                name: "IX_members_name",
                table: "members");

            migrationBuilder.DropIndex(
                name: "IX_member_coverages_coverage_report_id",
                table: "member_coverages");

            migrationBuilder.DropIndex(
                name: "IX_member_coverages_member_id_coverage_report_id",
                table: "member_coverages");

            migrationBuilder.DropIndex(
                name: "IX_invocations_invoked_member_id_member_id",
                table: "invocations");

            migrationBuilder.DropIndex(
                name: "IX_invocations_member_id",
                table: "invocations");

            migrationBuilder.DropIndex(
                name: "IX_files_csharp_project_id",
                table: "files");

            migrationBuilder.DropIndex(
                name: "IX_coverage_gaps_member_id_coverage_report_id",
                table: "coverage_gaps");

            migrationBuilder.CreateIndex(
                name: "IX_tool_attempts_experiment_run_id",
                table: "tool_attempts",
                column: "experiment_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_test_smells_project_id",
                table: "test_smells",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "IX_source_test_mappings_project_id",
                table: "source_test_mappings",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "IX_source_test_mapping_trace_steps_source_test_mapping_id",
                table: "source_test_mapping_trace_steps",
                column: "source_test_mapping_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_inventory_project_id",
                table: "candidate_inventory",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_inventory_project_id_selection_strategy",
                table: "candidate_inventory",
                columns: new[] { "project_id", "selection_strategy" });
        }
    }
}
