using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LinguaReadApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountModes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tags_Name",
                table: "Tags");

            migrationBuilder.AddColumn<string>(
                name: "NormalizedName",
                table: "Tags",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "UserId",
                table: "Tags",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.Sql("""
                CREATE TEMP TABLE tag_owners (
                    old_id integer NOT NULL,
                    owner_id uuid NOT NULL,
                    new_id integer,
                    normalized text NOT NULL,
                    PRIMARY KEY (old_id, owner_id)
                ) ON COMMIT DROP;

                INSERT INTO tag_owners (old_id, owner_id, normalized)
                SELECT DISTINCT tag."TagId", book."UserId", lower(regexp_replace(tag."Name", '^[[:space:]]+|[[:space:]]+$', '', 'g'))
                FROM "Tags" tag
                JOIN "BookTags" link ON link."TagId" = tag."TagId"
                JOIN "Books" book ON book."BookId" = link."BookId";

                -- A linkless tag can belong to the unambiguous original
                -- owner. Otherwise its ownership must be resolved by the host.
                INSERT INTO tag_owners (old_id, owner_id, normalized)
                SELECT tag."TagId", "Users"."Id", lower(regexp_replace(tag."Name", '^[[:space:]]+|[[:space:]]+$', '', 'g'))
                FROM "Tags" tag CROSS JOIN "Users"
                WHERE (SELECT count(*) FROM "Users") = 1
                  AND NOT EXISTS (SELECT 1 FROM tag_owners o WHERE o.old_id = tag."TagId");

                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Tags" tag WHERE NOT EXISTS (
                        SELECT 1 FROM tag_owners o WHERE o.old_id = tag."TagId")) THEN
                        RAISE EXCEPTION 'A legacy tag has ambiguous ownership.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM tag_owners WHERE length(normalized) NOT BETWEEN 1 AND 50) OR
                       EXISTS (SELECT 1 FROM tag_owners GROUP BY owner_id, normalized HAVING count(*) > 1) THEN
                        RAISE EXCEPTION 'Legacy tags contain invalid or colliding names for the same owner.';
                    END IF;
                END $$;

                UPDATE tag_owners o SET new_id = old_id
                WHERE o.owner_id = (
                    SELECT first_owner.owner_id FROM tag_owners first_owner
                    WHERE first_owner.old_id = o.old_id ORDER BY first_owner.owner_id LIMIT 1
                );
                UPDATE "Tags" tag SET "UserId" = o.owner_id, "NormalizedName" = o.normalized
                FROM tag_owners o WHERE tag."TagId" = o.old_id AND o.new_id = o.old_id;

                WITH split AS (
                    INSERT INTO "Tags" ("Name", "NormalizedName", "UserId")
                    SELECT tag."Name", o.normalized, o.owner_id
                    FROM tag_owners o JOIN "Tags" tag ON tag."TagId" = o.old_id WHERE o.new_id IS NULL
                    RETURNING "TagId", "UserId", "NormalizedName"
                )
                UPDATE tag_owners o SET new_id = split."TagId" FROM split
                WHERE o.new_id IS NULL AND o.owner_id = split."UserId" AND o.normalized = split."NormalizedName";

                UPDATE "BookTags" link SET "TagId" = o.new_id FROM tag_owners o, "Books" book
                WHERE o.old_id = link."TagId" AND book."BookId" = link."BookId" AND book."UserId" = o.owner_id
                  AND o.new_id <> o.old_id;
                """);

            migrationBuilder.CreateTable(
                name: "AccountAccess",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Role = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    NormalizedProfileName = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountAccess", x => x.UserId);
                    table.CheckConstraint("CK_AccountAccess_RoleAndProfileName", "(\"Mode\" = 'shared-local' AND \"Role\" = 'profile' AND \"NormalizedProfileName\" IS NOT NULL) OR\n(\"Mode\" = 'online' AND \"Role\" IN ('operator', 'learner') AND \"NormalizedProfileName\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_AccountAccess_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AccountAudits",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: true),
                    Action = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Result = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountAudits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AccountBrowserSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Context = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Generation = table.Column<Guid>(type: "uuid", nullable: false),
                    Stamp = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastActivityAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountBrowserSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AccountBrowserSessions_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AccountEmailClaims",
                columns: table => new
                {
                    AddressKey = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    HolderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Purpose = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountEmailClaims", x => x.AddressKey);
                    table.CheckConstraint("CK_AccountEmailClaims_Purpose", "(\"Purpose\" = 'verified' AND \"ExpiresAt\" IS NULL) OR\n(\"Purpose\" IN ('enrollment', 'email-change') AND \"ExpiresAt\" IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "AccountEnrollments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ExistingUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Role = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AddressKey = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Activated = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountEnrollments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AccountEnrollments_Users_ExistingUserId",
                        column: x => x.ExistingUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AccountGrants",
                columns: table => new
                {
                    Digest = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    Purpose = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: false),
                    Generation = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: false),
                    AddressKey = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Consumed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountGrants", x => x.Digest);
                });

            migrationBuilder.CreateTable(
                name: "AccountInstallations",
                columns: table => new
                {
                    Slot = table.Column<int>(type: "integer", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Generation = table.Column<Guid>(type: "uuid", nullable: false),
                    Ready = table.Column<bool>(type: "boolean", nullable: false),
                    BootstrapClosed = table.Column<bool>(type: "boolean", nullable: false),
                    IssuanceEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    RedemptionEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LearnerAccessEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    ConversionCheckpoint = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountInstallations", x => x.Slot);
                    table.CheckConstraint("CK_AccountInstallations_Mode", "\"Mode\" IN ('legacy-owner', 'shared-local', 'online')");
                    table.CheckConstraint("CK_AccountInstallations_Singleton", "\"Slot\" = 1");
                });

            migrationBuilder.CreateTable(
                name: "TermsImportReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    InputHash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    ResultJson = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TermsImportReceipts", x => new { x.UserId, x.Id });
                    table.ForeignKey(
                        name: "FK_TermsImportReceipts_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Tags_UserId_NormalizedName",
                table: "Tags",
                columns: new[] { "UserId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountAccess_NormalizedProfileName",
                table: "AccountAccess",
                column: "NormalizedProfileName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountAccess_Role",
                table: "AccountAccess",
                column: "Role",
                unique: true,
                filter: "\"Role\" = 'operator'");

            migrationBuilder.CreateIndex(
                name: "IX_AccountAudits_At",
                table: "AccountAudits",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_AccountBrowserSessions_Context",
                table: "AccountBrowserSessions",
                column: "Context",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountBrowserSessions_UserId",
                table: "AccountBrowserSessions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountEmailClaims_HolderId_Purpose",
                table: "AccountEmailClaims",
                columns: new[] { "HolderId", "Purpose" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountEnrollments_ExistingUserId",
                table: "AccountEnrollments",
                column: "ExistingUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountEnrollments_Role",
                table: "AccountEnrollments",
                column: "Role",
                unique: true,
                filter: "\"Role\" = 'operator' AND \"ClosedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AccountGrants_TargetId_Purpose",
                table: "AccountGrants",
                columns: new[] { "TargetId", "Purpose" });

            migrationBuilder.CreateIndex(
                name: "IX_AccountInstallations_Id",
                table: "AccountInstallations",
                column: "Id",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Tags_Users_UserId",
                table: "Tags",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "AccountInstallations" WHERE "Mode" <> 'legacy-owner') OR
                       EXISTS (SELECT 1 FROM "AccountAccess") THEN
                        RAISE EXCEPTION 'Restore the verified legacy checkpoint to downgrade a converted installation.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_Tags_Users_UserId",
                table: "Tags");

            migrationBuilder.DropTable(
                name: "AccountAccess");

            migrationBuilder.DropTable(
                name: "AccountAudits");

            migrationBuilder.DropTable(
                name: "AccountBrowserSessions");

            migrationBuilder.DropTable(
                name: "AccountEmailClaims");

            migrationBuilder.DropTable(
                name: "AccountEnrollments");

            migrationBuilder.DropTable(
                name: "AccountGrants");

            migrationBuilder.DropTable(
                name: "AccountInstallations");

            migrationBuilder.DropTable(
                name: "TermsImportReceipts");

            migrationBuilder.DropIndex(
                name: "IX_Tags_UserId_NormalizedName",
                table: "Tags");

            migrationBuilder.DropColumn(
                name: "NormalizedName",
                table: "Tags");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "Tags");

            migrationBuilder.CreateIndex(
                name: "IX_Tags_Name",
                table: "Tags",
                column: "Name",
                unique: true);
        }
    }
}
