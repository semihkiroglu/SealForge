using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TOKEN001_TokenOwnedSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PinPersist",
                table: "registered_tokens",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "TimestampUrl",
                table: "registered_tokens",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: false,
                defaultValue: "");

            // Adopt the legacy runtime settings only onto the already-enabled
            // registration. Values are copied verbatim: an overlong or
            // ill-formed historical value is omitted (blank URL, persistence
            // off) instead of being truncated or repaired.
            migrationBuilder.Sql("""
                UPDATE registered_tokens AS token
                SET "TimestampUrl" = settings."Value"
                FROM runtime_configuration AS settings
                WHERE token."Enabled" = true
                  AND settings."Key" = 'signing.timestamp_url'
                  AND char_length(settings."Value") <= 2048
                  AND settings."Value" ~* '^https?://[^/[:space:][:cntrl:]]'
                  AND settings."Value" !~ '[[:cntrl:]]'
                  AND position('@' in split_part(split_part(split_part(settings."Value", '/', 3), '?', 1), '#', 1)) = 0;
                """);

            migrationBuilder.Sql("""
                UPDATE registered_tokens AS token
                SET "PinPersist" = COALESCE((
                        SELECT lower(btrim(settings."Value")) = 'true'
                        FROM runtime_configuration AS settings
                        WHERE settings."Key" = 'token.pin_persist'
                    ), false)
                WHERE token."Enabled" = true;
                """);

            // The token now owns both values. Only these two obsolete keys are
            // removed; other runtime configuration is untouched.
            migrationBuilder.Sql("""
                DELETE FROM runtime_configuration
                WHERE "Key" IN ('signing.timestamp_url', 'token.pin_persist');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Restore the active token's values before the columns disappear so
            // a downgraded Web/Worker keeps the same signing policy. A retired
            // registration is not a policy source and is not restored.
            migrationBuilder.Sql("""
                INSERT INTO runtime_configuration ("Id", "Key", "Value", "Description", "IsRuntimeModifiable", "CreatedAt", "UpdatedAt")
                SELECT gen_random_uuid(), 'signing.timestamp_url', token."TimestampUrl",
                       'Timestamp authority URL.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
                FROM registered_tokens AS token
                WHERE token."Enabled" = true
                ON CONFLICT ("Key") DO UPDATE
                    SET "Value" = EXCLUDED."Value",
                        "Description" = EXCLUDED."Description",
                        "IsRuntimeModifiable" = TRUE,
                        "UpdatedAt" = CURRENT_TIMESTAMP;
                """);

            migrationBuilder.Sql("""
                INSERT INTO runtime_configuration ("Id", "Key", "Value", "Description", "IsRuntimeModifiable", "CreatedAt", "UpdatedAt")
                SELECT gen_random_uuid(), 'token.pin_persist',
                       CASE WHEN token."PinPersist" THEN 'true' ELSE 'false' END,
                       'Keep the worker RSA private key and encrypted PIN blob across worker restarts.',
                       TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
                FROM registered_tokens AS token
                WHERE token."Enabled" = true
                ON CONFLICT ("Key") DO UPDATE
                    SET "Value" = EXCLUDED."Value",
                        "Description" = EXCLUDED."Description",
                        "IsRuntimeModifiable" = TRUE,
                        "UpdatedAt" = CURRENT_TIMESTAMP;
                """);

            migrationBuilder.DropColumn(
                name: "PinPersist",
                table: "registered_tokens");

            migrationBuilder.DropColumn(
                name: "TimestampUrl",
                table: "registered_tokens");
        }
    }
}
