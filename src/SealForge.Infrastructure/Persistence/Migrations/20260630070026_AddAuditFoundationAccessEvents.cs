using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditFoundationAccessEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ActorApiClientId",
                table: "audit_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ActorType",
                table: "audit_events",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ActorUserId",
                table: "audit_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClientCorrelationId",
                table: "audit_events",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Endpoint",
                table: "audit_events",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EventType",
                table: "audit_events",
                type: "character varying(100)",
                maxLength: 100,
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

            migrationBuilder.AddColumn<Guid>(
                name: "JobId",
                table: "audit_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Outcome",
                table: "audit_events",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestId",
                table: "audit_events",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceIp",
                table: "audit_events",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "access_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EventType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ActorType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorApiClientId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceIp = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Endpoint = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    HttpMethod = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    HttpStatus = table.Column<int>(type: "integer", nullable: true),
                    JobId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClientCorrelationId = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    RequestId = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    SanitizedData = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_access_events", x => x.Id);
                });

            migrationBuilder.Sql(
                @"CREATE OR REPLACE FUNCTION sealforge_access_append_only()
                RETURNS TRIGGER AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'access_events is append-only: DELETE is not permitted';
                    ELSIF TG_OP = 'UPDATE' THEN
                        RAISE EXCEPTION 'access_events is append-only: UPDATE is not permitted';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;

                DROP TRIGGER IF EXISTS trg_access_events_append_only ON access_events;
                CREATE TRIGGER trg_access_events_append_only
                BEFORE UPDATE OR DELETE ON access_events
                FOR EACH ROW EXECUTE FUNCTION sealforge_access_append_only();");

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_ActorApiClientId",
                table: "audit_events",
                column: "ActorApiClientId");

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_ActorUserId",
                table: "audit_events",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_EventType",
                table: "audit_events",
                column: "EventType");

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_JobId",
                table: "audit_events",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_OccurredAt",
                table: "audit_events",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_access_events_ActorApiClientId",
                table: "access_events",
                column: "ActorApiClientId");

            migrationBuilder.CreateIndex(
                name: "IX_access_events_ActorUserId",
                table: "access_events",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_access_events_EventType",
                table: "access_events",
                column: "EventType");

            migrationBuilder.CreateIndex(
                name: "IX_access_events_JobId",
                table: "access_events",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_access_events_OccurredAt",
                table: "access_events",
                column: "OccurredAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                @"DROP TRIGGER IF EXISTS trg_access_events_append_only ON access_events;
                  DROP FUNCTION IF EXISTS sealforge_access_append_only();");

            migrationBuilder.DropTable(
                name: "access_events");

            migrationBuilder.DropIndex(
                name: "IX_audit_events_ActorApiClientId",
                table: "audit_events");

            migrationBuilder.DropIndex(
                name: "IX_audit_events_ActorUserId",
                table: "audit_events");

            migrationBuilder.DropIndex(
                name: "IX_audit_events_EventType",
                table: "audit_events");

            migrationBuilder.DropIndex(
                name: "IX_audit_events_JobId",
                table: "audit_events");

            migrationBuilder.DropIndex(
                name: "IX_audit_events_OccurredAt",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "ActorApiClientId",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "ActorType",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "ActorUserId",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "ClientCorrelationId",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "Endpoint",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "EventType",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "HttpMethod",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "HttpStatus",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "JobId",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "Outcome",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "RequestId",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "SourceIp",
                table: "audit_events");
        }
    }
}
