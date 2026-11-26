using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P14_ClusterForecast : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_analog_weight_hint",
                schema: "planner",
                table: "prediction_analog");

            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_abstain_reason",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_complexity",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_engine",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_source",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "contribution",
                schema: "planner",
                table: "prediction_analog");

            migrationBuilder.DropColumn(
                name: "distance",
                schema: "planner",
                table: "prediction_analog");

            migrationBuilder.DropColumn(
                name: "weight",
                schema: "planner",
                table: "prediction_analog");

            migrationBuilder.DropColumn(
                name: "weight_hint",
                schema: "planner",
                table: "prediction_analog");

            migrationBuilder.DropColumn(
                name: "breakdown",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "calibrated",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "calibration_q_hat",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "complexity",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "z",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "calibration_sample_size",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "usable_issue_count",
                schema: "planner",
                table: "prediction");

            // The count of the analogs is the old effective count, now a whole number (the cluster minus the excluded plus the added).
            migrationBuilder.RenameColumn(
                name: "effective_analog_count",
                schema: "planner",
                table: "prediction",
                newName: "analog_count");

            migrationBuilder.Sql("ALTER TABLE planner.prediction ALTER COLUMN analog_count TYPE integer USING round(analog_count)::integer;");

            migrationBuilder.AddColumn<int>(
                name: "cluster_size",
                schema: "planner",
                table: "prediction",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "cluster_similarity",
                schema: "planner",
                table: "prediction",
                type: "double precision",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "why_similar",
                schema: "planner",
                table: "prediction_analog",
                type: "jsonb",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "jsonb",
                oldDefaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddColumn<bool>(
                name: "cluster_merged",
                schema: "planner",
                table: "prediction",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "concepts",
                schema: "planner",
                table: "prediction",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "text_fallback",
                schema: "planner",
                table: "prediction",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "text_mode",
                schema: "planner",
                table: "prediction",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "concepts",
                schema: "planner",
                table: "issue_features",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "concepts_built_at",
                schema: "planner",
                table: "issue_features",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "concepts_version",
                schema: "planner",
                table: "issue_features",
                type: "text",
                nullable: true);

            // Plan 14: the parameters of the earlier engine mean nothing to this one. Every project starts again from the defaults and its index
            // version is raised, so that nothing cached with the old parameters is reused. The smallest group of people the analytics shows
            // (kMinGroup) is a setting of privacy, not of the method: it stays as the team lead set it.
            migrationBuilder.Sql(
                """
                UPDATE planner.project
                SET forecast_parameters = jsonb_build_object(
                        'alphaText', 0.6,
                        'alphaLabels', 0.2,
                        'alphaArea', 0.2,
                        'nMin', 5,
                        'sMin', 0.2,
                        'wMax', 10,
                        'epsBorder', 0.05,
                        'nCl', 10,
                        'analogsShown', 10,
                        'riskMediumFrom', 0.3,
                        'riskHighFrom', 0.6,
                        'trustHighN', 15,
                        'trustHighRatio', 3,
                        'trustMediumN', 8,
                        'trustMediumRatio', 5,
                        'textMode', 'words',
                        'seed', 42,
                        'kMinGroup', COALESCE((forecast_parameters ->> 'kMinGroup')::int, 5)),
                    index_version = index_version + 1;
                """);

            // Same rule as in P13: queued checks of deferred foreign keys must not meet a later ALTER TABLE of the same transaction.
            migrationBuilder.Sql("SET CONSTRAINTS ALL IMMEDIATE;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_abstain_reason",
                schema: "planner",
                table: "prediction",
                sql: "abstain_reason IN ('no_history', 'no_similar', 'too_few_issues', 'spread_too_large')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_cluster_similarity",
                schema: "planner",
                table: "prediction",
                sql: "cluster_similarity BETWEEN 0 AND 1");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_cluster_size",
                schema: "planner",
                table: "prediction",
                sql: "cluster_size > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_engine",
                schema: "planner",
                table: "prediction",
                sql: "engine IN ('simple', 'cluster')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_source",
                schema: "planner",
                table: "prediction",
                sql: "source IN ('simple', 'cluster')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_text_fallback",
                schema: "planner",
                table: "prediction",
                sql: "text_fallback IN ('index_incomplete', 'no_key', 'api_unavailable', 'invalid_response')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_text_mode",
                schema: "planner",
                table: "prediction",
                sql: "text_mode IN ('words', 'claude')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
            => throw new NotSupportedException(
                "P14_ClusterForecast drops the columns of the earlier engine (the distances, weights and calibration of saved forecasts) and resets the "
                + "forecast parameters of the projects: it cannot be undone. Restore a backup instead.");
    }
}
