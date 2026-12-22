using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace LinguaReadApi.Data.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261222090000_AddAccountDeepLKey")]
public sealed class AddAccountDeepLKey : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(
            name: "DeepLApiKey",
            table: "UserSettings",
            type: "text",
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "DeepLApiKey", table: "UserSettings");
}
