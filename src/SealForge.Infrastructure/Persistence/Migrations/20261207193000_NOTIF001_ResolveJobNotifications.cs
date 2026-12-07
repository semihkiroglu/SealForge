using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Infrastructure.Persistence;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Allows admin-attention job notifications to be resolved when the job
    /// leaves AwaitingPin or PendingApproval. Health notifications keep the
    /// existing source XOR rule.
    /// </summary>
    [DbContext(typeof(SealForgeDbContext))]
    [Migration("20261207193000_NOTIF001_ResolveJobNotifications")]
    public partial class NOTIF001_ResolveJobNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_notifications_source",
                table: "notifications");

            migrationBuilder.AddCheckConstraint(
                name: "CK_notifications_source",
                table: "notifications",
                sql: "(\"JobId\" IS NOT NULL AND \"JobStatus\" IS NOT NULL AND \"HealthCode\" IS NULL)\nOR (\"JobId\" IS NULL AND \"JobStatus\" IS NULL AND \"HealthCode\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_notifications_source",
                table: "notifications");

            migrationBuilder.AddCheckConstraint(
                name: "CK_notifications_source",
                table: "notifications",
                sql: "(\"JobId\" IS NOT NULL AND \"JobStatus\" IS NOT NULL AND \"HealthCode\" IS NULL AND \"ResolvedAt\" IS NULL)\nOR (\"JobId\" IS NULL AND \"JobStatus\" IS NULL AND \"HealthCode\" IS NOT NULL)");
        }
    }
}
