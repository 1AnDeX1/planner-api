using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P20_FeatureVariant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "feature_variant",
                schema: "planner",
                table: "prediction",
                type: "text",
                nullable: false,
                defaultValue: "creation");

            migrationBuilder.CreateTable(
                name: "issue_features_final",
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
                    built_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    concepts = table.Column<string[]>(type: "text[]", nullable: true),
                    concepts_version = table.Column<string>(type: "text", nullable: true),
                    concepts_built_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_issue_features_final", x => x.issue_id);
                    table.ForeignKey(
                        name: "fk_issue_features_final_issue_id",
                        column: x => x.issue_id,
                        principalSchema: "planner",
                        principalTable: "issue",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_feature_variant",
                schema: "planner",
                table: "prediction",
                sql: "feature_variant IN ('creation', 'final')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "issue_features_final",
                schema: "planner");

            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_feature_variant",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "feature_variant",
                schema: "planner",
                table: "prediction");
        }
    }
}
