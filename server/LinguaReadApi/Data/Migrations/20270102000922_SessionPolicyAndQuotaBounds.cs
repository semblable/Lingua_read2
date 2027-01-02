using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaReadApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class SessionPolicyAndQuotaBounds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PersistentOnline",
                table: "AccountBrowserSessions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Before the policy flag, only online sessions issued for exactly
            // 90 days persisted. Never promote legacy or shared-local sessions.
            migrationBuilder.Sql("""
                UPDATE "AccountBrowserSessions" s SET "PersistentOnline" = TRUE
                FROM "AccountAccess" a
                WHERE a."UserId" = s."UserId" AND a."Mode" = 'online'
                  AND s."ExpiresAt" - s."CreatedAt" = interval '90 days';

                UPDATE "AccountDeepLQuotas" q SET "Enabled" = FALSE
                WHERE q."Enabled" AND NOT EXISTS (
                  SELECT 1 FROM "UserSettings" u WHERE u."UserId" = q."UserId" AND u."DeepLApiKey" IS NOT NULL);

                ALTER TABLE "UserSettings"
                  ALTER COLUMN "ReaderContentWidth" SET DEFAULT 680,
                  ALTER COLUMN "ReaderParagraphIndent" SET DEFAULT FALSE,
                  ALTER COLUMN "LineSpacing" SET DEFAULT 1.75;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AccountDeepLQuotas_Bounds",
                table: "AccountDeepLQuotas",
                sql: "\"LearnerLimit\" >= 1 AND \"TotalLimit\" >= \"LearnerLimit\" AND \"Used\" >= 0 AND \"Month\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "UserSettings"
                  ALTER COLUMN "ReaderContentWidth" SET DEFAULT 740,
                  ALTER COLUMN "ReaderParagraphIndent" SET DEFAULT TRUE,
                  ALTER COLUMN "LineSpacing" SET DEFAULT 1.5;
                """);
            migrationBuilder.DropCheckConstraint(
                name: "CK_AccountDeepLQuotas_Bounds",
                table: "AccountDeepLQuotas");

            migrationBuilder.DropColumn(
                name: "PersistentOnline",
                table: "AccountBrowserSessions");
        }
    }
}
