using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaReadApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSrsReviewDurationMs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DurationMs",
                table: "SrsReviewLogs",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    LOCK TABLE "SrsReviewLogs" IN ACCESS EXCLUSIVE MODE;
                    IF EXISTS (SELECT 1 FROM "SrsReviewLogs" WHERE "DurationMs" IS NOT NULL) THEN
                        RAISE EXCEPTION 'SRS review duration data exists. Preserve/export it before a schema downgrade.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropColumn(
                name: "DurationMs",
                table: "SrsReviewLogs");
        }
    }
}
