using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P06_Sync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sync_run",
                schema: "planner",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    fetched_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    upserted_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    eligible_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    ineligible_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    watermark_before = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    watermark_after = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "text", nullable: true),
                    hangfire_job_id = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sync_run", x => x.id);
                    table.CheckConstraint("ck_sync_run_kind", "kind IN ('full', 'incremental', 'recompute')");
                    table.CheckConstraint("ck_sync_run_status", "status IN ('queued', 'running', 'succeeded', 'failed', 'cancelled')");
                    table.ForeignKey(
                        name: "fk_sync_run_asp_net_users_requested_by_user_id",
                        column: x => x.requested_by_user_id,
                        principalSchema: "identity",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_sync_run_project_project_id",
                        column: x => x.project_id,
                        principalSchema: "planner",
                        principalTable: "project",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sync_run_project_started",
                schema: "planner",
                table: "sync_run",
                columns: new[] { "project_id", "started_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_sync_run_requested_by_user_id",
                schema: "planner",
                table: "sync_run",
                column: "requested_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_sync_run_active_project",
                schema: "planner",
                table: "sync_run",
                column: "project_id",
                unique: true,
                filter: "status IN ('queued', 'running')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sync_run",
                schema: "planner");
        }
    }
}
