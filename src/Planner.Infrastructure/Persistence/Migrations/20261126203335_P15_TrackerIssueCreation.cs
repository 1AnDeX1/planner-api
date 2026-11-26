using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P15_TrackerIssueCreation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "allow_issue_creation",
                schema: "planner",
                table: "tracker_connection",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "linked_source",
                schema: "planner",
                table: "prediction",
                type: "text",
                nullable: false,
                defaultValue: "manual");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_linked_source",
                schema: "planner",
                table: "prediction",
                sql: "linked_source IN ('manual', 'created')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_linked_source",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "allow_issue_creation",
                schema: "planner",
                table: "tracker_connection");

            migrationBuilder.DropColumn(
                name: "linked_source",
                schema: "planner",
                table: "prediction");
        }
    }
}
