using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class REALMS001_ExplicitProviderAndName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Step 1: Add nullable ProviderType column (no default, rows stay NULL until backfill).
            migrationBuilder.AddColumn<string>(
                name: "ProviderType",
                table: "auth_realms",
                type: "character varying(20)",
                nullable: true);

            // Step 2: Backfill ProviderType and Enabled from legacy columns.
            // PostgreSQL mixed-case column names must be double-quoted.
            migrationBuilder.Sql(@"
                UPDATE auth_realms
                SET ""ProviderType"" = CASE WHEN ""IsBuiltIn"" THEN 'Local' ELSE 'Ldap' END,
                    ""Enabled"" = ""IsBuiltIn"" OR (""Enabled"" AND ""ShowOnLogin"");
            ");

            // Step 3: Make ProviderType non-nullable after backfill.
            migrationBuilder.AlterColumn<string>(
                name: "ProviderType",
                table: "auth_realms",
                type: "character varying(20)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldNullable: true);

            // Step 4: Drop old index and old Name column before renaming DisplayName.
            migrationBuilder.DropIndex(
                name: "IX_auth_realms_Name",
                table: "auth_realms");

            migrationBuilder.DropColumn(
                name: "Name",
                table: "auth_realms");

            // Step 5: Rename DisplayName to Name (already varchar(255)).
            migrationBuilder.RenameColumn(
                name: "DisplayName",
                table: "auth_realms",
                newName: "Name");

            // Step 6: Drop legacy columns.
            migrationBuilder.DropColumn(
                name: "IsBuiltIn",
                table: "auth_realms");

            migrationBuilder.DropColumn(
                name: "ShowOnLogin",
                table: "auth_realms");

            // Step 7: Add nullable DeletedAt before the partial index that uses it.
            migrationBuilder.AddColumn<DateTimeOffset?>(
                name: "DeletedAt",
                table: "auth_realms",
                type: "timestamp with time zone",
                nullable: true);

            // Step 8: Add stored computed column NormalizedName.
            migrationBuilder.AddColumn<string>(
                name: "NormalizedName",
                table: "auth_realms",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true,
                computedColumnSql: "lower(\"Name\")",
                stored: true);

            // Fail with an actionable message instead of an opaque unique-index
            // violation when retained display names collide case-insensitively.
            migrationBuilder.Sql(@"
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM auth_realms
                        GROUP BY lower(""Name"")
                        HAVING count(*) > 1
                    ) THEN
                        RAISE EXCEPTION 'REALMS001: duplicate realm names exist after the label migration; make live realm names unique case-insensitively and rerun.';
                    END IF;
                END $$;
            ");

            // Step 9: Create new indexes from the model.
            migrationBuilder.CreateIndex(
                name: "IX_auth_realms_NormalizedName",
                table: "auth_realms",
                column: "NormalizedName",
                unique: true,
                filter: "\"DeletedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_auth_realms_ProviderType",
                table: "auth_realms",
                column: "ProviderType",
                unique: true,
                filter: "\"ProviderType\" = 'Local'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.NotSupportedException(
                "The REALMS001 migration drops legacy columns (IsBuiltIn, ShowOnLogin) "
                + "and renames DisplayName to Name. Removed technical names and flags "
                + "cannot be recovered. Restoration requires a pre-migration backup.");
        }
    }
}
