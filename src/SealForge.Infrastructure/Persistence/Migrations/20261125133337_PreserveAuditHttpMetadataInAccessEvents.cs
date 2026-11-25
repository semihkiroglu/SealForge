using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PreserveAuditHttpMetadataInAccessEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Historical audit rows may still carry transport fields. Copy each
            // such row into access_events with its original Id before the audit
            // columns disappear. Required access fields fall back so the copy
            // cannot violate the access_events schema. A rollback keeps the
            // copied access rows, so re-applying Up must not insert duplicates.
            migrationBuilder.Sql(
                """
                INSERT INTO access_events (
                    "Id", "OccurredAt", "EventType", "Outcome", "ActorType",
                    "ActorUserId", "ActorApiClientId", "SourceIp", "Endpoint",
                    "HttpMethod", "HttpStatus", "JobId", "ClientCorrelationId",
                    "RequestId", "SanitizedData")
                SELECT
                    "Id", "OccurredAt",
                    COALESCE("EventType", "Category"),
                    COALESCE("Outcome", 'Unknown'),
                    COALESCE("ActorType", 'Unknown'),
                    "ActorUserId", "ActorApiClientId", "SourceIp",
                    "Endpoint", "HttpMethod", "HttpStatus",
                    "JobId", "ClientCorrelationId", "RequestId", "SanitizedData"
                FROM audit_events
                WHERE "Endpoint" IS NOT NULL
                   OR "HttpMethod" IS NOT NULL
                   OR "HttpStatus" IS NOT NULL
                ON CONFLICT ("Id") DO NOTHING;
                """);

            migrationBuilder.DropColumn(
                name: "Endpoint",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "HttpMethod",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "HttpStatus",
                table: "audit_events");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Endpoint",
                table: "audit_events",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HttpMethod",
                table: "audit_events",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HttpStatus",
                table: "audit_events",
                type: "integer",
                nullable: true);

            // Restore audit HTTP metadata from the copied events by original Id.
            // The audit append-only trigger must pause for this rollback write.
            // access_events stays untouched: it is only read here.
            migrationBuilder.Sql(
                """
                ALTER TABLE audit_events DISABLE TRIGGER trg_audit_events_append_only;
                """);

            migrationBuilder.Sql(
                """
                UPDATE audit_events AS a
                SET "Endpoint" = e."Endpoint",
                    "HttpMethod" = e."HttpMethod",
                    "HttpStatus" = e."HttpStatus"
                FROM access_events AS e
                WHERE e."Id" = a."Id"
                  AND (e."Endpoint" IS NOT NULL
                       OR e."HttpMethod" IS NOT NULL
                       OR e."HttpStatus" IS NOT NULL);
                """);

            migrationBuilder.Sql(
                """
                ALTER TABLE audit_events ENABLE TRIGGER trg_audit_events_append_only;
                """);
        }
    }
}
