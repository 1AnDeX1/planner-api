using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P18_SyncSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "auto_sync_mode",
                schema: "planner",
                table: "project",
                type: "text",
                nullable: false,
                defaultValue: "off");

            migrationBuilder.AddCheckConstraint(
                name: "ck_project_auto_sync_mode",
                schema: "planner",
                table: "project",
                sql: "auto_sync_mode IN ('off', 'hourly', 'every_6h', 'daily')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_project_auto_sync_mode",
                schema: "planner",
                table: "project");

            migrationBuilder.DropColumn(
                name: "auto_sync_mode",
                schema: "planner",
                table: "project");
        }
    }
}
