using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P07_Predictions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "prediction",
                schema: "planner",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    title = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    issue_type = table.Column<string>(type: "text", nullable: true),
                    components = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    labels = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    complexity = table.Column<short>(type: "smallint", nullable: true),
                    user_estimate_minutes = table.Column<int>(type: "integer", nullable: true),
                    as_of = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    linked_external_key = table.Column<string>(type: "text", nullable: true),
                    linked_issue_id = table.Column<Guid>(type: "uuid", nullable: true),
                    actual_active_minutes = table.Column<int>(type: "integer", nullable: true),
                    actual_filled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    abstain_reason = table.Column<string>(type: "text", nullable: true),
                    p15_minutes = table.Column<int>(type: "integer", nullable: true),
                    p50_minutes = table.Column<int>(type: "integer", nullable: true),
                    p85_minutes = table.Column<int>(type: "integer", nullable: true),
                    source = table.Column<string>(type: "text", nullable: true),
                    confidence = table.Column<string>(type: "text", nullable: true),
                    z = table.Column<double>(type: "double precision", nullable: true),
                    risk_exceed_probability = table.Column<double>(type: "double precision", nullable: true),
                    risk_level = table.Column<string>(type: "text", nullable: true),
                    effective_analog_count = table.Column<double>(type: "double precision", nullable: false),
                    usable_issue_count = table.Column<int>(type: "integer", nullable: false),
                    calibrated = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    calibration_q_hat = table.Column<double>(type: "double precision", nullable: true),
                    calibration_sample_size = table.Column<int>(type: "integer", nullable: true),
                    breakdown = table.Column<string>(type: "jsonb", nullable: true),
                    engine = table.Column<string>(type: "text", nullable: false),
                    model_version = table.Column<string>(type: "text", nullable: false),
                    parameters = table.Column<string>(type: "jsonb", nullable: false),
                    params_hash = table.Column<string>(type: "text", nullable: false),
                    index_version = table.Column<int>(type: "integer", nullable: false),
                    previous_result = table.Column<string>(type: "jsonb", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prediction", x => x.id);
                    table.CheckConstraint("ck_prediction_abstain_reason", "abstain_reason IN ('no_history', 'too_few_issues', 'spread_too_large')");
                    table.CheckConstraint("ck_prediction_complexity", "complexity BETWEEN 1 AND 10");
                    table.CheckConstraint("ck_prediction_confidence", "confidence IN ('low', 'medium', 'high')");
                    table.CheckConstraint("ck_prediction_engine", "engine IN ('simple', 'combined', 'methodA', 'methodB', 'projectMedian', 'typeMedian')");
                    table.CheckConstraint("ck_prediction_percentiles", "p15_minutes IS NULL OR (p15_minutes <= p50_minutes AND p50_minutes <= p85_minutes)");
                    table.CheckConstraint("ck_prediction_revision", "revision >= 1");
                    table.CheckConstraint("ck_prediction_risk_exceed_probability", "risk_exceed_probability BETWEEN 0 AND 1");
                    table.CheckConstraint("ck_prediction_risk_level", "risk_level IN ('low', 'medium', 'high')");
                    table.CheckConstraint("ck_prediction_source", "source IN ('simple', 'combined', 'method_a')");
                    table.CheckConstraint("ck_prediction_status", "status IN ('ok', 'abstained')");
                    table.CheckConstraint("ck_prediction_status_abstain_reason", "(status = 'abstained') = (abstain_reason IS NOT NULL)");
                    table.CheckConstraint("ck_prediction_status_p50", "(status = 'ok') = (p50_minutes IS NOT NULL)");
                    table.CheckConstraint("ck_prediction_user_estimate_minutes", "user_estimate_minutes > 0");
                    table.ForeignKey(
                        name: "fk_prediction_asp_net_users_created_by_user_id",
                        column: x => x.created_by_user_id,
                        principalSchema: "identity",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_prediction_issue_linked_issue_id",
                        column: x => x.linked_issue_id,
                        principalSchema: "planner",
                        principalTable: "issue",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_prediction_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "planner",
                        principalTable: "project",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "prediction_analog",
                schema: "planner",
                columns: table => new
                {
                    prediction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    analog_issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false, defaultValue: "analog"),
                    rank = table.Column<short>(type: "smallint", nullable: false),
                    distance = table.Column<double>(type: "double precision", nullable: false),
                    similarity = table.Column<double>(type: "double precision", nullable: false),
                    weight = table.Column<double>(type: "double precision", nullable: false, defaultValue: 0.0),
                    active_minutes = table.Column<int>(type: "integer", nullable: false),
                    original_estimate_minutes = table.Column<int>(type: "integer", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    weight_hint = table.Column<string>(type: "text", nullable: false, defaultValue: "normal"),
                    excluded_by_user = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    exclusion_reason = table.Column<string>(type: "text", nullable: true),
                    exclusion_note = table.Column<string>(type: "text", nullable: true),
                    added_manually = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    why_similar = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    contribution = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prediction_analog", x => new { x.prediction_id, x.analog_issue_id });
                    table.CheckConstraint("ck_prediction_analog_exclusion_reason", "exclusion_reason IN ('other_technology', 'anomaly', 'too_old', 'other')");
                    table.CheckConstraint("ck_prediction_analog_kind", "kind IN ('analog', 'nearest')");
                    table.CheckConstraint("ck_prediction_analog_weight_hint", "weight_hint IN ('less', 'normal', 'more')");
                    table.ForeignKey(
                        name: "fk_prediction_analog_issue_analog_issue_id",
                        column: x => x.analog_issue_id,
                        principalSchema: "planner",
                        principalTable: "issue",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_prediction_analog_predictions_prediction_id",
                        column: x => x.prediction_id,
                        principalSchema: "planner",
                        principalTable: "prediction",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_prediction_linked_external_key",
                schema: "planner",
                table: "prediction",
                column: "linked_external_key",
                filter: "linked_external_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_prediction_linked_issue",
                schema: "planner",
                table: "prediction",
                column: "linked_issue_id",
                filter: "linked_issue_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_prediction_project_created",
                schema: "planner",
                table: "prediction",
                columns: new[] { "project_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_prediction_project_with_actual",
                schema: "planner",
                table: "prediction",
                column: "project_id",
                filter: "actual_active_minutes IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_prediction_user_created",
                schema: "planner",
                table: "prediction",
                columns: new[] { "created_by_user_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_prediction_analog_analog_issue_id",
                schema: "planner",
                table: "prediction_analog",
                column: "analog_issue_id");

            // NO ACTION is checked at the end of each cascaded statement, and PostgreSQL deletes the issues of a project in a statement of
            // its own, before the forecasts' analogs are gone; a deferred check runs at commit, when they are. A direct delete of an issue that
            // is an analog still fails (23503), at the commit. Same reason and same remedy as status_interval in P04_Issues (EF cannot express it).
            migrationBuilder.Sql(
                "ALTER TABLE planner.prediction_analog ALTER CONSTRAINT fk_prediction_analog_issue_analog_issue_id DEFERRABLE INITIALLY DEFERRED;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "prediction_analog",
                schema: "planner");

            migrationBuilder.DropTable(
                name: "prediction",
                schema: "planner");
        }
    }
}
