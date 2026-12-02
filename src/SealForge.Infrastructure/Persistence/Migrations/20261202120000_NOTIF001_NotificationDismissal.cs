using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SealForge.Infrastructure.Persistence.Migrations;

/// <summary>
/// Adds soft dismissal for notifications. Dismissed rows stay in the table so
/// the unique (user, job, status) guard keeps suppressing duplicate notices; a
/// genuinely new job status or a re-raised health warning still creates a new
/// visible row.
/// </summary>
[DbContext(typeof(SealForgeDbContext))]
[Migration("20261202120000_NOTIF001_NotificationDismissal")]
public sealed class NOTIF001_NotificationDismissal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "DismissedAt",
            table: "notifications",
            type: "timestamp with time zone",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DismissedAt",
            table: "notifications");
    }
}
