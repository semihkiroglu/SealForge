using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CertificateSigningPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No legacy signing state is silently converted into certificate-use authority.
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM signing_assignments)
                       OR EXISTS (SELECT 1 FROM runtime_configuration WHERE "Key" IN (
                           'token.selected_slot', 'token.selected_label', 'token.selected_thumbprint', 'token.source_lib',
                           'token.registered_label', 'token.registered_serial', 'token.certificate_inventory',
                           'artifacts.per_job_post_download_expiry', 'session.idle_timeout', 'session.absolute_lifetime',
                           'mfa.freshness_window', 'PKCS11_EXTRA_LIBS', 'pkcs11.extra_libs', 'worker.pkcs11_extra_libs', 'Worker:Pkcs11ExtraLibs'))
                       OR EXISTS (SELECT 1 FROM signing_jobs WHERE "Status" IN
                           ('Created', 'Queued', 'Processing', 'BlockedByTokenState', 'AwaitingAdminApproval'))
                    THEN
                        RAISE EXCEPTION 'SEALFORGE_UPGRADE_REQUIRED: Legacy signing state is incompatible. No data was changed. Back up and follow docs/signing-permissions-upgrade.md before retrying.';
                    END IF;
                END $$;
                """);


            migrationBuilder.Sql("""
                INSERT INTO runtime_configuration ("Id", "Key", "Value", "Description", "IsRuntimeModifiable", "CreatedAt", "UpdatedAt")
                VALUES (gen_random_uuid(), 'signing.timestamp_url', 'https://timestamp.digicert.com', 'Timestamp authority URL.', true, now(), now()),
                       (gen_random_uuid(), 'pkcs11.modules', '', 'Additional PKCS#11 module paths, one per line.', true, now(), now())
                ON CONFLICT ("Key") DO NOTHING;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_signing_assignments_api_clients_ApiClientId",
                table: "signing_assignments");

            migrationBuilder.DropPrimaryKey(
                name: "PK_signing_assignments",
                table: "signing_assignments");

            migrationBuilder.DropIndex(
                name: "IX_signing_assignments_ApiClientId",
                table: "signing_assignments");

            migrationBuilder.DropColumn(
                name: "CertificateThumbprint",
                table: "signing_assignments");

            migrationBuilder.RenameTable(
                name: "signing_assignments",
                newName: "signing_permissions");

            migrationBuilder.AddColumn<Guid>(
                name: "ApiClientId",
                table: "signing_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CertificateFingerprint",
                table: "signing_jobs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CertificateThumbprint",
                table: "signing_jobs",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PermissionRevision",
                table: "signing_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RegisteredTokenId",
                table: "signing_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SigningAssignmentId",
                table: "signing_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TokenCertificateId",
                table: "signing_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "Revision",
                table: "signing_permissions",
                type: "uuid",
                nullable: false);

            migrationBuilder.AddColumn<Guid>(
                name: "TokenCertificateId",
                table: "signing_permissions",
                type: "uuid",
                nullable: false);

            migrationBuilder.AddPrimaryKey(
                name: "PK_signing_permissions",
                table: "signing_permissions",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "registered_tokens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SlotId = table.Column<decimal>(type: "numeric(20,0)", precision: 20, scale: 0, nullable: false),
                    ModulePath = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    Label = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    Serial = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    Manufacturer = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_registered_tokens", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "token_certificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RegisteredTokenId = table.Column<Guid>(type: "uuid", nullable: false),
                    Label = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    Thumbprint = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    KeyId = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    Der = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_token_certificates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_token_certificates_registered_tokens_RegisteredTokenId",
                        column: x => x.RegisteredTokenId,
                        principalTable: "registered_tokens",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_signing_jobs_ApiClientId",
                table: "signing_jobs",
                column: "ApiClientId");

            migrationBuilder.CreateIndex(
                name: "IX_signing_jobs_SigningAssignmentId",
                table: "signing_jobs",
                column: "SigningAssignmentId");

            migrationBuilder.CreateIndex(
                name: "IX_signing_permissions_ApiClientId_TokenCertificateId",
                table: "signing_permissions",
                columns: new[] { "ApiClientId", "TokenCertificateId" },
                unique: true,
                filter: "\"ApiClientId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_signing_permissions_TokenCertificateId",
                table: "signing_permissions",
                column: "TokenCertificateId");

            migrationBuilder.CreateIndex(
                name: "IX_signing_permissions_UserId_TokenCertificateId",
                table: "signing_permissions",
                columns: new[] { "UserId", "TokenCertificateId" },
                unique: true,
                filter: "\"UserId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_signing_permissions_principal",
                table: "signing_permissions",
                sql: "(\"UserId\" IS NOT NULL) <> (\"ApiClientId\" IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_registered_tokens_Enabled",
                table: "registered_tokens",
                column: "Enabled",
                unique: true,
                filter: "\"Enabled\" = true");

            migrationBuilder.CreateIndex(
                name: "IX_token_certificates_RegisteredTokenId_Fingerprint",
                table: "token_certificates",
                columns: new[] { "RegisteredTokenId", "Fingerprint" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_signing_permissions_api_clients_ApiClientId",
                table: "signing_permissions",
                column: "ApiClientId",
                principalTable: "api_clients",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_signing_permissions_token_certificates_TokenCertificateId",
                table: "signing_permissions",
                column: "TokenCertificateId",
                principalTable: "token_certificates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_signing_permissions_users_UserId",
                table: "signing_permissions",
                column: "UserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
            => throw new NotSupportedException("Downgrade cannot preserve certificate permissions and job ownership. Restore a verified backup with its matching application version instead.");
    }
}
