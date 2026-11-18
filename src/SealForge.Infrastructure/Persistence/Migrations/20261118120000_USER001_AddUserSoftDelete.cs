using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SealForgeDbContext))]
[Migration("20261118120000_USER001_AddUserSoftDelete")]
public sealed class USER001_AddUserSoftDelete : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "DeletedAt",
            table: "users",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "DeletedAt",
            table: "user_identities",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "NormalizedUsername",
            table: "user_identities",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true,
            computedColumnSql: "lower(\"Username\")",
            stored: true);

        migrationBuilder.CreateIndex(
            name: "IX_users_DeletedAt",
            table: "users",
            column: "DeletedAt");

        migrationBuilder.CreateIndex(
            name: "IX_user_identities_AuthRealmId_NormalizedUsername",
            table: "user_identities",
            columns: new[] { "AuthRealmId", "NormalizedUsername" },
            unique: true,
            filter: "\"DeletedAt\" IS NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_users_DeletedAt",
            table: "users");
        migrationBuilder.DropIndex(
            name: "IX_user_identities_AuthRealmId_NormalizedUsername",
            table: "user_identities");
        migrationBuilder.DropColumn(name: "DeletedAt", table: "users");
        migrationBuilder.DropColumn(name: "DeletedAt", table: "user_identities");
        migrationBuilder.DropColumn(name: "NormalizedUsername", table: "user_identities");
    }
}
