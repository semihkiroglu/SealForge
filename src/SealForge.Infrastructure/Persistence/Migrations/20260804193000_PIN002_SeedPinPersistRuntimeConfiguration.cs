using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class PIN002_SeedPinPersistRuntimeConfiguration : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            INSERT INTO runtime_configuration ("Id", "Key", "Value", "Description", "IsRuntimeModifiable", "CreatedAt", "UpdatedAt")
            VALUES (
                'cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a10',
                'token.pin_persist',
                'false',
                'Keep the worker RSA private key and encrypted PIN blob across worker restarts.',
                TRUE,
                CURRENT_TIMESTAMP,
                CURRENT_TIMESTAMP)
            ON CONFLICT ("Key") DO UPDATE
                SET "Description" = EXCLUDED."Description",
                    "IsRuntimeModifiable" = TRUE;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM runtime_configuration
            WHERE "Key" = 'token.pin_persist';
            """);
    }
}
