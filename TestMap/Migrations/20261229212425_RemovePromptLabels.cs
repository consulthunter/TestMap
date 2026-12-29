using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TestMap.Migrations
{
    /// <inheritdoc />
    public partial class RemovePromptLabels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "test_categories",
                table: "members");

            migrationBuilder.DropColumn(
                name: "test_intent",
                table: "members");

            migrationBuilder.DropColumn(
                name: "test_metadata_confidence",
                table: "members");

            migrationBuilder.DropColumn(
                name: "test_metadata_prompt_version",
                table: "members");

            migrationBuilder.DropColumn(
                name: "test_metadata_source",
                table: "members");

            migrationBuilder.DropColumn(
                name: "candidate_metadata_json",
                table: "candidate_methods");

            migrationBuilder.DropColumn(
                name: "test_intentions_summary",
                table: "candidate_methods");

            migrationBuilder.DropColumn(
                name: "type_construction_summary",
                table: "candidate_methods");

            migrationBuilder.DropColumn(
                name: "candidate_metadata_json",
                table: "candidate_inventory");

            migrationBuilder.DropColumn(
                name: "test_intentions_summary",
                table: "candidate_inventory");

            migrationBuilder.DropColumn(
                name: "type_construction_summary",
                table: "candidate_inventory");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "test_categories",
                table: "members",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "test_intent",
                table: "members",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "test_metadata_confidence",
                table: "members",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "test_metadata_prompt_version",
                table: "members",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "test_metadata_source",
                table: "members",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "candidate_metadata_json",
                table: "candidate_methods",
                type: "TEXT",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "test_intentions_summary",
                table: "candidate_methods",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "type_construction_summary",
                table: "candidate_methods",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "candidate_metadata_json",
                table: "candidate_inventory",
                type: "TEXT",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "test_intentions_summary",
                table: "candidate_inventory",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "type_construction_summary",
                table: "candidate_inventory",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }
    }
}
