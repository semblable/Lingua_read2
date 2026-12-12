using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LinguaReadApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddNamedDecksSavedSearchesAndPortableTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsImported",
                table: "SrsReviewLogs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "NamedDeckId",
                table: "SrsCardReviews",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PortableSourceId",
                table: "SrsCardReviews",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DestinationDeckId",
                table: "SrsBulkOperations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AfterNamedDeckId",
                table: "SrsBulkOperationItems",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BeforeNamedDeckId",
                table: "SrsBulkOperationItems",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SrsNamedDecks",
                columns: table => new
                {
                    SrsNamedDeckId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LanguageId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SrsNamedDecks", x => x.SrsNamedDeckId);
                    table.ForeignKey(
                        name: "FK_SrsNamedDecks_Languages_LanguageId",
                        column: x => x.LanguageId,
                        principalTable: "Languages",
                        principalColumn: "LanguageId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SrsNamedDecks_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SrsSavedSearches",
                columns: table => new
                {
                    SrsSavedSearchId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LanguageId = table.Column<int>(type: "integer", nullable: false),
                    DeckId = table.Column<int>(type: "integer", nullable: true),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    FiltersJson = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SrsSavedSearches", x => x.SrsSavedSearchId);
                    table.ForeignKey(
                        name: "FK_SrsSavedSearches_Languages_LanguageId",
                        column: x => x.LanguageId,
                        principalTable: "Languages",
                        principalColumn: "LanguageId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SrsSavedSearches_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SrsCardReviews_NamedDeckId",
                table: "SrsCardReviews",
                column: "NamedDeckId");

            migrationBuilder.CreateIndex(
                name: "IX_SrsCardReviews_UserId_PortableSourceId",
                table: "SrsCardReviews",
                columns: new[] { "UserId", "PortableSourceId" },
                unique: true,
                filter: "\"PortableSourceId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SrsNamedDecks_LanguageId",
                table: "SrsNamedDecks",
                column: "LanguageId");

            migrationBuilder.CreateIndex(
                name: "IX_SrsNamedDecks_UserId_LanguageId_NormalizedName",
                table: "SrsNamedDecks",
                columns: new[] { "UserId", "LanguageId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SrsSavedSearches_LanguageId",
                table: "SrsSavedSearches",
                column: "LanguageId");

            migrationBuilder.CreateIndex(
                name: "IX_SrsSavedSearches_UserId_LanguageId",
                table: "SrsSavedSearches",
                columns: new[] { "UserId", "LanguageId" });

            migrationBuilder.AddForeignKey(
                name: "FK_SrsCardReviews_SrsNamedDecks_NamedDeckId",
                table: "SrsCardReviews",
                column: "NamedDeckId",
                principalTable: "SrsNamedDecks",
                principalColumn: "SrsNamedDeckId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    LOCK TABLE "SrsNamedDecks", "SrsSavedSearches", "SrsCardReviews", "SrsReviewLogs", "SrsBulkOperations"
                        IN ACCESS EXCLUSIVE MODE;
                    IF EXISTS (SELECT 1 FROM "SrsNamedDecks")
                        OR EXISTS (SELECT 1 FROM "SrsSavedSearches")
                        OR EXISTS (SELECT 1 FROM "SrsCardReviews" WHERE "PortableSourceId" IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM "SrsReviewLogs" WHERE "IsImported")
                        OR EXISTS (SELECT 1 FROM "SrsBulkOperations" WHERE "Action" = 'move') THEN
                        RAISE EXCEPTION 'SRS deck, saved search, or transfer history exists. Preserve it before a schema downgrade.';
                    END IF;
                END $$
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_SrsCardReviews_SrsNamedDecks_NamedDeckId",
                table: "SrsCardReviews");

            migrationBuilder.DropTable(
                name: "SrsNamedDecks");

            migrationBuilder.DropTable(
                name: "SrsSavedSearches");

            migrationBuilder.DropIndex(
                name: "IX_SrsCardReviews_NamedDeckId",
                table: "SrsCardReviews");

            migrationBuilder.DropIndex(
                name: "IX_SrsCardReviews_UserId_PortableSourceId",
                table: "SrsCardReviews");

            migrationBuilder.DropColumn(
                name: "IsImported",
                table: "SrsReviewLogs");

            migrationBuilder.DropColumn(
                name: "NamedDeckId",
                table: "SrsCardReviews");

            migrationBuilder.DropColumn(
                name: "PortableSourceId",
                table: "SrsCardReviews");

            migrationBuilder.DropColumn(
                name: "DestinationDeckId",
                table: "SrsBulkOperations");

            migrationBuilder.DropColumn(
                name: "AfterNamedDeckId",
                table: "SrsBulkOperationItems");

            migrationBuilder.DropColumn(
                name: "BeforeNamedDeckId",
                table: "SrsBulkOperationItems");
        }
    }
}
