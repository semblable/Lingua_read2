using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaReadApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class UpgradeAccountKeysAndTags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Some installations applied AddAccountModes before the switch from
            // btrim to POSIX whitespace. Keep the existing IDs and book links.
            migrationBuilder.Sql("""
                LOCK TABLE "Tags" IN SHARE ROW EXCLUSIVE MODE;
                CREATE TEMP TABLE tag_key_upgrade ON COMMIT DROP AS
                SELECT "TagId", "UserId",
                       lower(regexp_replace("Name", '^[[:space:]]+|[[:space:]]+$', '', 'g')) AS normalized
                FROM "Tags";

                DO $$
                DECLARE conflict record;
                BEGIN
                    SELECT "UserId", array_agg("TagId" ORDER BY "TagId") AS ids
                    INTO conflict
                    FROM tag_key_upgrade
                    GROUP BY "UserId", normalized
                    HAVING count(*) > 1 OR length(normalized) NOT BETWEEN 1 AND 50
                    ORDER BY "UserId", min("TagId") LIMIT 1;
                    IF FOUND THEN
                        RAISE EXCEPTION 'Invalid or colliding book tags for owner %, tag IDs %. Correct the names before retrying the upgrade.',
                            conflict."UserId", conflict.ids;
                    END IF;
                END $$;

                UPDATE "Tags" tag SET "NormalizedName" = k.normalized
                FROM tag_key_upgrade k
                WHERE k."TagId" = tag."TagId" AND tag."NormalizedName" IS DISTINCT FROM k.normalized;
                """);

            migrationBuilder.AddColumn<int>(
                name: "EmailNormalizationVersion",
                table: "AccountInstallations",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Whitespace cleanup preserves identity and remains valid on the older schema.
            migrationBuilder.DropColumn(
                name: "EmailNormalizationVersion",
                table: "AccountInstallations");
        }
    }
}
