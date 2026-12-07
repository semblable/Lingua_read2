using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LinguaReadApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSrsBulkOperationsAndCardMetadataRevision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MetadataRevision",
                table: "SrsCardReviews",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "SrsBulkOperations",
                columns: table => new
                {
                    SrsBulkOperationId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LanguageId = table.Column<int>(type: "integer", nullable: false),
                    OperationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TagPayload = table.Column<string>(type: "text", nullable: true),
                    RequestedCount = table.Column<int>(type: "integer", nullable: false),
                    AffectedCount = table.Column<int>(type: "integer", nullable: false),
                    SkippedCount = table.Column<int>(type: "integer", nullable: false),
                    SkippedSummaryJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UndoneAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UndoneCount = table.Column<int>(type: "integer", nullable: true),
                    UndoConflictsJson = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SrsBulkOperations", x => x.SrsBulkOperationId);
                    table.ForeignKey(
                        name: "FK_SrsBulkOperations_Languages_LanguageId",
                        column: x => x.LanguageId,
                        principalTable: "Languages",
                        principalColumn: "LanguageId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SrsBulkOperations_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SrsBulkOperationItems",
                columns: table => new
                {
                    SrsBulkOperationItemId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SrsBulkOperationId = table.Column<int>(type: "integer", nullable: false),
                    SrsCardReviewId = table.Column<int>(type: "integer", nullable: false),
                    Term = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    RevisionBefore = table.Column<int>(type: "integer", nullable: false),
                    RevisionAfter = table.Column<int>(type: "integer", nullable: false),
                    BeforeTags = table.Column<string>(type: "text", nullable: true),
                    AfterTags = table.Column<string>(type: "text", nullable: true),
                    BeforeIsSuspended = table.Column<bool>(type: "boolean", nullable: false),
                    AfterIsSuspended = table.Column<bool>(type: "boolean", nullable: false),
                    BeforeSuspendReason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    AfterSuspendReason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SrsBulkOperationItems", x => x.SrsBulkOperationItemId);
                    table.ForeignKey(
                        name: "FK_SrsBulkOperationItems_SrsBulkOperations_SrsBulkOperationId",
                        column: x => x.SrsBulkOperationId,
                        principalTable: "SrsBulkOperations",
                        principalColumn: "SrsBulkOperationId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SrsBulkOperationItems_SrsBulkOperationId",
                table: "SrsBulkOperationItems",
                column: "SrsBulkOperationId");

            migrationBuilder.CreateIndex(
                name: "IX_SrsBulkOperations_LanguageId",
                table: "SrsBulkOperations",
                column: "LanguageId");

            migrationBuilder.CreateIndex(
                name: "IX_SrsBulkOperations_UserId_LanguageId_CreatedAt",
                table: "SrsBulkOperations",
                columns: new[] { "UserId", "LanguageId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SrsBulkOperations_UserId_OperationId",
                table: "SrsBulkOperations",
                columns: new[] { "UserId", "OperationId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SrsBulkOperationItems");

            migrationBuilder.DropTable(
                name: "SrsBulkOperations");

            migrationBuilder.DropColumn(
                name: "MetadataRevision",
                table: "SrsCardReviews");
        }
    }
}
