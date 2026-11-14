using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P04_Issues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "issue",
                schema: "planner",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "text", nullable: false),
                    external_key = table.Column<string>(type: "text", nullable: false),
                    issue_type = table.Column<string>(type: "text", nullable: false),
                    priority = table.Column<string>(type: "text", nullable: true),
                    parent_external_key = table.Column<string>(type: "text", nullable: true),
                    summary = table.Column<string>(type: "text", nullable: false),
                    description_plain = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    components = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    labels = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    created_ext_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolution = table.Column<string>(type: "text", nullable: true),
                    final_status_id = table.Column<Guid>(type: "uuid", nullable: true),
                    original_estimate_minutes = table.Column<int>(type: "integer", nullable: true),
                    story_points = table.Column<decimal>(type: "numeric(7,2)", precision: 7, scale: 2, nullable: true),
                    time_spent_minutes = table.Column<int>(type: "integer", nullable: true),
                    primary_person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    active_minutes = table.Column<int>(type: "integer", nullable: true),
                    episodes = table.Column<short>(type: "smallint", nullable: true),
                    reopened = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    active_time_mapping_version = table.Column<int>(type: "integer", nullable: true),
                    is_eligible = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    ineligible_reason = table.Column<string>(type: "text", nullable: true),
                    snapshot_quality = table.Column<string>(type: "text", nullable: false, defaultValue: "unknown"),
                    deleted_in_tracker = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    external_updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    url = table.Column<string>(type: "text", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_issue", x => x.id);
                    table.CheckConstraint("ck_issue_active_minutes", "active_minutes >= 0");
                    table.CheckConstraint("ck_issue_eligible_has_facts", "NOT is_eligible OR (completed_at IS NOT NULL AND active_minutes IS NOT NULL)");
                    table.CheckConstraint("ck_issue_eligible_has_reason", "is_eligible OR ineligible_reason IS NOT NULL");
                    table.CheckConstraint("ck_issue_ineligible_reason", "ineligible_reason IN ('not_completed', 'no_history', 'no_in_work_time', 'below_min_threshold', 'excluded_resolution', 'snapshot_inconsistent')");
                    table.CheckConstraint("ck_issue_snapshot_quality", "snapshot_quality IN ('reliable', 'reconstructed', 'inconsistent', 'unknown')");
                    table.ForeignKey(
                        name: "fk_issue_project_status_final_status_id",
                        column: x => x.final_status_id,
                        principalSchema: "planner",
                        principalTable: "project_status",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_issue_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "planner",
                        principalTable: "project",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_issue_tracker_people_primary_person_id",
                        column: x => x.primary_person_id,
                        principalSchema: "planner",
                        principalTable: "tracker_person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "issue_features",
                schema: "planner",
                columns: table => new
                {
                    issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature_version = table.Column<int>(type: "integer", nullable: false),
                    issue_type = table.Column<string>(type: "text", nullable: false),
                    components = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    labels = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    summary = table.Column<string>(type: "text", nullable: false),
                    description_plain = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    tokens = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    story_points = table.Column<decimal>(type: "numeric(7,2)", precision: 7, scale: 2, nullable: true),
                    complexity = table.Column<short>(type: "smallint", nullable: true),
                    complexity_mapping_version = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    built_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_issue_features", x => x.issue_id);
                    table.CheckConstraint("ck_issue_features_complexity", "complexity BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "fk_issue_features_issue_id",
                        column: x => x.issue_id,
                        principalSchema: "planner",
                        principalTable: "issue",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "issue_raw_history",
                schema: "planner",
                columns: table => new
                {
                    issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    source_version = table.Column<string>(type: "text", nullable: false),
                    fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_issue_raw_history", x => x.issue_id);
                    table.ForeignKey(
                        name: "fk_issue_raw_history_issue_issue_id",
                        column: x => x.issue_id,
                        principalSchema: "planner",
                        principalTable: "issue",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "status_interval",
                schema: "planner",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<short>(type: "smallint", nullable: false),
                    project_status_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    person_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_status_interval", x => x.id);
                    table.CheckConstraint("ck_status_interval_end_after_start", "end_at IS NULL OR end_at > start_at");
                    table.ForeignKey(
                        name: "fk_status_interval_issues_issue_id",
                        column: x => x.issue_id,
                        principalSchema: "planner",
                        principalTable: "issue",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_status_interval_project_status_project_status_id",
                        column: x => x.project_status_id,
                        principalSchema: "planner",
                        principalTable: "project_status",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_status_interval_tracker_people_person_id",
                        column: x => x.person_id,
                        principalSchema: "planner",
                        principalTable: "tracker_person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_issue_eligible_completed",
                schema: "planner",
                table: "issue",
                columns: new[] { "project_id", "completed_at" },
                descending: new[] { false, true },
                filter: "is_eligible AND NOT deleted_in_tracker");

            migrationBuilder.CreateIndex(
                name: "ix_issue_eligible_type",
                schema: "planner",
                table: "issue",
                columns: new[] { "project_id", "issue_type" },
                filter: "is_eligible");

            migrationBuilder.CreateIndex(
                name: "ix_issue_final_status_id",
                schema: "planner",
                table: "issue",
                column: "final_status_id");

            migrationBuilder.CreateIndex(
                name: "ix_issue_key",
                schema: "planner",
                table: "issue",
                columns: new[] { "project_id", "external_key" });

            migrationBuilder.CreateIndex(
                name: "ix_issue_key_trgm",
                schema: "planner",
                table: "issue",
                column: "external_key")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_issue_mapping_version",
                schema: "planner",
                table: "issue",
                columns: new[] { "project_id", "active_time_mapping_version" });

            migrationBuilder.CreateIndex(
                name: "ix_issue_person",
                schema: "planner",
                table: "issue",
                column: "primary_person_id",
                filter: "primary_person_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_issue_summary_trgm",
                schema: "planner",
                table: "issue",
                column: "summary")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_issue_updated",
                schema: "planner",
                table: "issue",
                columns: new[] { "project_id", "external_updated_at" });

            migrationBuilder.CreateIndex(
                name: "ux_issue_project_external_id",
                schema: "planner",
                table: "issue",
                columns: new[] { "project_id", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_issue_features_complexity_mapping_version",
                schema: "planner",
                table: "issue_features",
                column: "complexity_mapping_version");

            migrationBuilder.CreateIndex(
                name: "ix_issue_features_components",
                schema: "planner",
                table: "issue_features",
                column: "components")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "ix_issue_features_issue_type",
                schema: "planner",
                table: "issue_features",
                column: "issue_type");

            migrationBuilder.CreateIndex(
                name: "ix_issue_features_labels",
                schema: "planner",
                table: "issue_features",
                column: "labels")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "ix_status_interval_issue_start",
                schema: "planner",
                table: "status_interval",
                columns: new[] { "issue_id", "start_at" });

            migrationBuilder.CreateIndex(
                name: "ix_status_interval_person_id",
                schema: "planner",
                table: "status_interval",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_status_interval_project_status_id",
                schema: "planner",
                table: "status_interval",
                column: "project_status_id");

            migrationBuilder.CreateIndex(
                name: "ux_status_interval_issue_seq",
                schema: "planner",
                table: "status_interval",
                columns: new[] { "issue_id", "seq" },
                unique: true);

            // A status used by an interval cannot be deleted, yet deleting a project must still cascade to its statuses and issues.
            // RESTRICT and NO ACTION are checked after each cascaded statement, and PostgreSQL deletes the statuses before the
            // intervals; a deferred check runs at commit, when the intervals are gone. A direct delete of a used status still fails (23503).
            migrationBuilder.Sql(
                "ALTER TABLE planner.status_interval ALTER CONSTRAINT fk_status_interval_project_status_project_status_id DEFERRABLE INITIALLY DEFERRED;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "issue_features",
                schema: "planner");

            migrationBuilder.DropTable(
                name: "issue_raw_history",
                schema: "planner");

            migrationBuilder.DropTable(
                name: "status_interval",
                schema: "planner");

            migrationBuilder.DropTable(
                name: "issue",
                schema: "planner");
        }
    }
}
