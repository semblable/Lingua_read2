using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaReadApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSrsCardRemoval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsRemoved",
                table: "SrsCardReviews",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    LOCK TABLE "SrsCardReviews" IN ACCESS EXCLUSIVE MODE;
                    IF EXISTS (SELECT 1 FROM "SrsCardReviews" WHERE "IsRemoved") THEN
                        RAISE EXCEPTION 'Removed flashcards exist. Preserve their removal state before a schema downgrade.';
                    END IF;
                END $$
                """);

            migrationBuilder.DropColumn(
                name: "IsRemoved",
                table: "SrsCardReviews");
        }
    }
}
