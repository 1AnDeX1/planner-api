using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P16_SprintPlanning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int[]>(
                name: "sample_minutes",
                schema: "planner",
                table: "prediction",
                type: "integer[]",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sprint_plan",
                schema: "planner",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    capacity_minutes = table.Column<int>(type: "integer", nullable: false),
                    confidence = table.Column<double>(type: "double precision", nullable: false),
                    iterations = table.Column<int>(type: "integer", nullable: false),
                    seed = table.Column<long>(type: "bigint", nullable: false),
                    params_hash = table.Column<string>(type: "character(64)", nullable: false),
                    result = table.Column<string>(type: "jsonb", nullable: false),
                    computed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sprint_plan", x => x.id);
                    table.CheckConstraint("ck_sprint_plan_capacity_minutes", "capacity_minutes > 0");
                    table.CheckConstraint("ck_sprint_plan_confidence", "confidence IN (0.5, 0.7, 0.85, 0.95)");
                    table.CheckConstraint("ck_sprint_plan_iterations", "iterations BETWEEN 2000 AND 50000");
                    table.ForeignKey(
                        name: "fk_sprint_plan_asp_net_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalSchema: "identity",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_sprint_plan_project_project_id",
                        column: x => x.project_id,
                        principalSchema: "planner",
                        principalTable: "project",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sprint_plan_item",
                schema: "planner",
                columns: table => new
                {
                    plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    prediction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sprint_plan_item", x => new { x.plan_id, x.prediction_id });
                    table.CheckConstraint("ck_sprint_plan_item_position", "position >= 1");
                    table.ForeignKey(
                        name: "fk_sprint_plan_item_prediction_prediction_id",
                        column: x => x.prediction_id,
                        principalSchema: "planner",
                        principalTable: "prediction",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_sprint_plan_item_sprint_plan_plan_id",
                        column: x => x.plan_id,
                        principalSchema: "planner",
                        principalTable: "sprint_plan",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_sample_minutes",
                schema: "planner",
                table: "prediction",
                sql: "sample_minutes IS NULL OR (status = 'ok' AND cardinality(sample_minutes) = analog_count)");

            migrationBuilder.CreateIndex(
                name: "ix_sprint_plan_owner_user_id",
                schema: "planner",
                table: "sprint_plan",
                column: "owner_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_sprint_plan_project_owner_name",
                schema: "planner",
                table: "sprint_plan",
                columns: new[] { "project_id", "owner_user_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sprint_plan_item_prediction_id",
                schema: "planner",
                table: "sprint_plan_item",
                column: "prediction_id");

            migrationBuilder.CreateIndex(
                name: "ux_sprint_plan_item_plan_position",
                schema: "planner",
                table: "sprint_plan_item",
                columns: new[] { "plan_id", "position" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sprint_plan_item",
                schema: "planner");

            migrationBuilder.DropTable(
                name: "sprint_plan",
                schema: "planner");

            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_sample_minutes",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "sample_minutes",
                schema: "planner",
                table: "prediction");
        }
    }
}
