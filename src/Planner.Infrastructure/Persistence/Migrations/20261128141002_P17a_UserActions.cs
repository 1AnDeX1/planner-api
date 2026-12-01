using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Planner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class P17a_UserActions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "user_actions",
                schema: "planner",
                table: "prediction",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{\"excluded\":[],\"forced\":[]}'::jsonb");

            // The actions of the forecasts that exist are in the flags of their analogs, as far as those were stored: a refusal kept none, and
            // an exclusion below the shown cut has no row (defect 43). Both stay lost; what the rows hold becomes the state of the forecast.
            // The reason keeps the spelling of the column it is copied from; an empty note is no note.
            migrationBuilder.Sql(
                """
                UPDATE planner.prediction AS p
                SET user_actions = jsonb_build_object(
                    'excluded', COALESCE((
                        SELECT jsonb_agg(
                                   jsonb_build_object('issueId', a.analog_issue_id, 'reason', a.exclusion_reason, 'note', NULLIF(a.exclusion_note, ''))
                                   ORDER BY a.rank, a.analog_issue_id)
                        FROM planner.prediction_analog AS a
                        WHERE a.prediction_id = p.id AND a.excluded_by_user), '[]'::jsonb),
                    'forced', COALESCE((
                        SELECT jsonb_agg(a.analog_issue_id ORDER BY a.rank, a.analog_issue_id)
                        FROM planner.prediction_analog AS a
                        WHERE a.prediction_id = p.id AND a.added_manually), '[]'::jsonb))
                WHERE EXISTS (
                    SELECT 1 FROM planner.prediction_analog AS a
                    WHERE a.prediction_id = p.id AND (a.excluded_by_user OR a.added_manually));
                """);

            // Constraints that wait for the commit are checked now, so that the table can be altered in the same transaction
            // (docs/operations.md).
            migrationBuilder.Sql("SET CONSTRAINTS ALL IMMEDIATE;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_prediction_user_actions",
                schema: "planner",
                table: "prediction",
                sql: "jsonb_typeof(user_actions) = 'object'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_prediction_user_actions",
                schema: "planner",
                table: "prediction");

            migrationBuilder.DropColumn(
                name: "user_actions",
                schema: "planner",
                table: "prediction");
        }
    }
}
