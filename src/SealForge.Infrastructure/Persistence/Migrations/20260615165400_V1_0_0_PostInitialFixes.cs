using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V1_0_0_PostInitialFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ── Runtime Configuration table ───────────────────────────
            migrationBuilder.CreateTable(
                name: "runtime_configuration",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    Value = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    IsRuntimeModifiable = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_runtime_configuration", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_runtime_configuration_Key",
                table: "runtime_configuration",
                column: "Key",
                unique: true);

            // ── Indexes on signing_jobs for lease/retention queries ──
            migrationBuilder.CreateIndex(
                name: "IX_signing_jobs_LeasedBy",
                table: "signing_jobs",
                column: "LeasedBy");

            migrationBuilder.CreateIndex(
                name: "IX_signing_jobs_LeaseExpiresAt",
                table: "signing_jobs",
                column: "LeaseExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_signing_jobs_Status",
                table: "signing_jobs",
                column: "Status");

            // ── Append-only guard for audit_events ──────────────────
            // Prevents UPDATE and DELETE on audit_events table.
            // Only INSERT is allowed. Errors on any UPDATE or DELETE with a clear message.
            migrationBuilder.Sql(
                @"
                CREATE OR REPLACE FUNCTION sealforge_audit_append_only()
                RETURNS TRIGGER AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'audit_events is append-only: DELETE is not permitted';
                    ELSIF TG_OP = 'UPDATE' THEN
                        RAISE EXCEPTION 'audit_events is append-only: UPDATE is not permitted';
                    END IF;
                    RETURN NULL;
                END;
                $$ LANGUAGE plpgsql;

                DROP TRIGGER IF EXISTS trg_audit_events_append_only ON audit_events;
                CREATE TRIGGER trg_audit_events_append_only
                    BEFORE UPDATE OR DELETE ON audit_events
                    FOR EACH ROW
                    EXECUTE FUNCTION sealforge_audit_append_only();
                ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Remove append-only trigger
            migrationBuilder.Sql(
                @"
                DROP TRIGGER IF EXISTS trg_audit_events_append_only ON audit_events;
                DROP FUNCTION IF EXISTS sealforge_audit_append_only();
                ");

            // Drop signing_jobs indexes
            migrationBuilder.DropIndex(
                name: "IX_signing_jobs_LeasedBy",
                table: "signing_jobs");

            migrationBuilder.DropIndex(
                name: "IX_signing_jobs_LeaseExpiresAt",
                table: "signing_jobs");

            migrationBuilder.DropIndex(
                name: "IX_signing_jobs_Status",
                table: "signing_jobs");

            // Drop runtime_configuration table
            migrationBuilder.DropTable(
                name: "runtime_configuration");
        }
    }
}
