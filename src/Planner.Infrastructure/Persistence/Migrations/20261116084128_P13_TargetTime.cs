using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P13_TargetTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Plan 13 / ADR 0014: the target time replaces the active time, so everything derived from the old values is wrong and is dropped
            // here (the rows of issues, their snapshots, the forecasts and their analogs); the next full import fills them again.
            // Users, connections, projects, members, runs and the audit log stay. Nothing is converted: the renames below only keep the
            // columns, they never carry an old value (there are no rows left).
            migrationBuilder.Sql("DELETE FROM planner.prediction_analog;");
            migrationBuilder.Sql("DELETE FROM planner.prediction;");
            migrationBuilder.Sql("DELETE FROM planner.issue;");
            migrationBuilder.Sql(
                """
                UPDATE planner.project
                SET last_full_sync_at = NULL,
                    sync_watermark = NULL,
                    index_version = index_version + 1,
                    eligibility_settings = jsonb_build_object(
                        'minTargetMinutes', COALESCE((eligibility_settings ->> 'minActiveMinutes')::int, 10),
                        'excludedResolutions', COALESCE(eligibility_settings -> 'excludedResolutions', '[]'::jsonb));
                """);

            // The deletes above leave checks of deferred foreign keys (status_interval, prediction_analog, ...) queued until the end of the transaction,
            // and PostgreSQL refuses to ALTER a table that has such queued checks (55006 "pending trigger events"): a database with data could not be
            // migrated. They are run now, so that the schema changes below start clean. (A database without rows never showed it.)
            migrationBuilder.Sql("SET CONSTRAINTS ALL IMMEDIATE;");

            migrationBuilder.DropForeignKey(
                name: "fk_issue_project_status_final_status_id",
                schema: "planner",
                table: "issue");

            migrationBuilder.DropTable(
                name: "issue_raw_history",
                schema: "planner");

            migrationBuilder.DropTable(
                name: "status_interval",
                schema: "planner");

            migrationBuilder.DropTable(
                name: "project_status",
                schema: "planner");

            migrationBuilder.DropIndex(
                name: "ix_prediction_project_with_actual",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropIndex(
                name: "ix_issue_final_status_id",
                schema: "planner",
                table: "issue");

            migrationBuilder.DropIndex(
                name: "ix_issue_mapping_version",
                schema: "planner",
                table: "issue");

            migrationBuilder.DropCheckConstraint(
                name: "ck_issue_active_minutes",
                schema: "planner",
                table: "issue");

            migrationBuilder.DropCheckConstraint(
                name: "ck_issue_eligible_has_facts",
                schema: "planner",
                table: "issue");

            migrationBuilder.DropCheckConstraint(
                name: "ck_issue_ineligible_reason",
                schema: "planner",
                table: "issue");

            migrationBuilder.DropColumn(
                name: "mapping_version",
                schema: "planner",
                table: "project");

            migrationBuilder.DropColumn(
                name: "work_calendar",
                schema: "planner",
                table: "project");

            migrationBuilder.DropColumn(
                name: "active_minutes",
                schema: "planner",
                table: "issue");

            migrationBuilder.DropColumn(
                name: "episodes",
                schema: "planner",
                table: "issue");

            migrationBuilder.DropColumn(
                name: "final_status_id",
                schema: "planner",
                table: "issue");

            migrationBuilder.RenameColumn(
                name: "active_minutes",
                schema: "planner",
                table: "prediction_analog",
                newName: "target_minutes");

            migrationBuilder.RenameColumn(
                name: "actual_active_minutes",
                schema: "planner",
                table: "prediction",
                newName: "actual_effort_minutes");

            migrationBuilder.RenameColumn(
                name: "reopened",
                schema: "planner",
                table: "issue",
                newName: "is_done");

            migrationBuilder.RenameColumn(
                name: "active_time_mapping_version",
                schema: "planner",
                table: "issue",
                newName: "target_minutes");

            migrationBuilder.AddColumn<int>(
                name: "work_day_minutes",
                schema: "planner",
                table: "project",
                type: "integer",
                nullable: false,
                defaultValue: 480);

            migrationBuilder.AddColumn<string>(
                name: "target_source",
                schema: "planner",
                table: "prediction_analog",
                type: "text",
                nullable: false,
                defaultValue: "worklog");

            migrationBuilder.AddColumn<string>(
                name: "story_points_origin",
                schema: "planner",
                table: "issue_features",
                type: "text",
                nullable: false,
                defaultValue: "none");

            migrationBuilder.AddColumn<bool>(
                name: "completion_before_created",
                schema: "planner",
                table: "issue",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "target_source",
                schema: "planner",
                table: "issue",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_project_work_day_minutes",
                schema: "planner",
                table: "project",
                sql: "work_day_minutes BETWEEN 1 AND 1440");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_analog_target_source",
                schema: "planner",
                table: "prediction_analog",
                sql: "target_source IN ('worklog', 'estimate')");

            migrationBuilder.CreateIndex(
                name: "ix_prediction_project_with_actual",
                schema: "planner",
                table: "prediction",
                column: "project_id",
                filter: "actual_effort_minutes IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_features_story_points_origin",
                schema: "planner",
                table: "issue_features",
                sql: "story_points_origin IN ('none', 'creation', 'first_set')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_completed_is_done",
                schema: "planner",
                table: "issue",
                sql: "completed_at IS NULL OR is_done");

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_completion_before_created",
                schema: "planner",
                table: "issue",
                sql: "NOT completion_before_created OR completed_at IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_eligible_has_facts",
                schema: "planner",
                table: "issue",
                sql: "NOT is_eligible OR (is_done AND completed_at IS NOT NULL AND target_minutes IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_ineligible_reason",
                schema: "planner",
                table: "issue",
                sql: "ineligible_reason IN ('not_completed', 'no_completed_at', 'no_target', 'below_min_threshold', 'excluded_resolution', 'snapshot_inconsistent')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_target_minutes",
                schema: "planner",
                table: "issue",
                sql: "target_minutes IS NULL OR target_minutes > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_target_pair",
                schema: "planner",
                table: "issue",
                sql: "(target_minutes IS NULL) = (target_source IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_target_source",
                schema: "planner",
                table: "issue",
                sql: "target_source IN ('worklog', 'estimate')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException(
                "P13_TargetTime drops the status roles, the timeline, the calendar and the raw history and the data derived from them; it cannot be reversed. Recreate the database instead.");
        }
    }
}
