using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P17_Backlog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_linked_source",
                schema: "planner",
                table: "prediction");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_linked_source",
                schema: "planner",
                table: "prediction",
                sql: "linked_source IN ('manual', 'created', 'backlog')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_linked_source",
                schema: "planner",
                table: "prediction");

            // The narrower constraint would refuse these rows: their links stay and count as made by hand. Constraints that wait for the
            // commit are checked now, so that the table can be altered in the same transaction (docs/operations.md).
            migrationBuilder.Sql("UPDATE planner.prediction SET linked_source = 'manual' WHERE linked_source = 'backlog';");
            migrationBuilder.Sql("SET CONSTRAINTS ALL IMMEDIATE;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_linked_source",
                schema: "planner",
                table: "prediction",
                sql: "linked_source IN ('manual', 'created')");
        }
    }
}
