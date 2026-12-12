using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaReadApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSrsScheduleRepair : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SchedulingRevision",
                table: "SrsReviewLogs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "SchedulingRevision",
                table: "SrsCardReviews",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    LOCK TABLE "SrsCardReviews", "SrsReviewLogs" IN ACCESS EXCLUSIVE MODE;
                    IF EXISTS (SELECT 1 FROM "SrsCardReviews" WHERE "SchedulingRevision" <> 0)
                        OR EXISTS (SELECT 1 FROM "SrsReviewLogs" WHERE "SchedulingRevision" <> 0) THEN
                        RAISE EXCEPTION 'SRS scheduling repair history exists. Preserve it before a schema downgrade.';
                    END IF;
                END $$
                """);

            migrationBuilder.DropColumn(
                name: "SchedulingRevision",
                table: "SrsReviewLogs");

            migrationBuilder.DropColumn(
                name: "SchedulingRevision",
                table: "SrsCardReviews");
        }
    }
}
