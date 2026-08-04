using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class SETTINGS001_SeedRuntimeConfiguration : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            INSERT INTO runtime_configuration ("Id", "Key", "Value", "Description", "IsRuntimeModifiable", "CreatedAt", "UpdatedAt")
            VALUES
                ('cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a01', 'artifacts.debug_retention', 'false', 'Keep artifacts for debugging; disables automatic artifact deletion.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
                ('cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a02', 'artifacts.retention.never_downloaded_ttl', '1440', 'How long an artifact may remain pending before it is deleted.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
                ('cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a03', 'artifacts.retention.post_download_ttl', '60', 'Fallback retention for artifacts after a successful download.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
                ('cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a04', 'artifacts.retention.failed_input_ttl', '1440', 'How long failed input artifacts are retained for diagnostics.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
                ('cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a05', 'artifacts.retention.per_job_post_download_expiry', '30', 'Retention applied when a job is marked as downloaded.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
                ('cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a06', 'artifacts.retention.sweep_interval', '15', 'How often the worker checks for expired artifacts.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
                ('cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a07', 'auth.session_idle_timeout', '15', 'Maximum time without a server-validated activity signal.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
                ('cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a08', 'auth.session_absolute_lifetime', '60', 'Hard maximum lifetime of an interactive session; activity cannot extend it.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
                ('cc01ab7d-5bb1-45fa-83a2-7c09cfdd8a09', 'auth.mfa_freshness_window', '5', 'How long a successful MFA verification authorizes high-risk actions.', TRUE, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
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
            WHERE "Key" IN (
                'artifacts.debug_retention',
                'artifacts.retention.never_downloaded_ttl',
                'artifacts.retention.post_download_ttl',
                'artifacts.retention.failed_input_ttl',
                'artifacts.retention.per_job_post_download_expiry',
                'artifacts.retention.sweep_interval',
                'auth.session_idle_timeout',
                'auth.session_absolute_lifetime',
                'auth.mfa_freshness_window');
            """);
    }
}
