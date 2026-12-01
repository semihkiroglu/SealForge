using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SealForge.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SealForgeDbContext))]
[Migration("20261201120000_JobApprovalAndNotificationHistory")]
public sealed class JobApprovalAndNotificationHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("RequiresAdminApproval", "signing_permissions",
            type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<bool>("RequiresAdminApproval", "signing_jobs",
            type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<DateTimeOffset>("ApprovedAt", "signing_jobs",
            type: "timestamp with time zone", nullable: true);

        // The legacy status represented missing PIN provisioning only.
        migrationBuilder.Sql("""
            UPDATE signing_jobs SET "Status" = 'AwaitingPin' WHERE "Status" = 'AwaitingAdminApproval';
            """);

        migrationBuilder.CreateTable(
            name: "notifications",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                JobId = table.Column<Guid>(type: "uuid", nullable: true),
                JobStatus = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                HealthCode = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                Message = table.Column<string>(type: "text", nullable: false),
                Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_notifications", x => x.Id);
                table.ForeignKey("FK_notifications_users_UserId", x => x.UserId, "users", "Id",
                    onDelete: ReferentialAction.Cascade);
                table.CheckConstraint("CK_notifications_source",
                    """
                    ("JobId" IS NOT NULL AND "JobStatus" IS NOT NULL AND "HealthCode" IS NULL AND "ResolvedAt" IS NULL)
                    OR ("JobId" IS NULL AND "JobStatus" IS NULL AND "HealthCode" IS NOT NULL)
                    """);
            });

        migrationBuilder.CreateIndex("IX_notifications_UserId_Timestamp_Id", "notifications", new[] { "UserId", "Timestamp", "Id" });
        migrationBuilder.CreateIndex("IX_notifications_UserId_JobId_JobStatus", "notifications", new[] { "UserId", "JobId", "JobStatus" },
            unique: true, filter: "\"JobId\" IS NOT NULL");
        migrationBuilder.CreateIndex("IX_notifications_UserId_HealthCode", "notifications", new[] { "UserId", "HealthCode" },
            unique: true, filter: "\"HealthCode\" IS NOT NULL AND \"ResolvedAt\" IS NULL");

        migrationBuilder.Sql("""
            INSERT INTO notifications ("Id", "UserId", "HealthCode", "Message", "Timestamp", "ReadAt")
            SELECT gen_random_uuid(), "UserId", "Key", 'Health warning: ' || "Key", "AcknowledgedAtUtc", "AcknowledgedAtUtc"
            FROM notification_acknowledgements WHERE "Source" = 'Health';
            """);
        migrationBuilder.DropTable("notification_acknowledgements");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // A downgraded worker must not sign a job still waiting for a decision.
        migrationBuilder.Sql("""
            UPDATE signing_jobs SET "Status" = 'Cancelled', "CompletedAt" = COALESCE("CompletedAt", CURRENT_TIMESTAMP)
            WHERE "Status" IN ('PendingApproval', 'Rejected');
            UPDATE signing_jobs SET "Status" = 'AwaitingAdminApproval' WHERE "Status" = 'AwaitingPin';
            """);

        migrationBuilder.DropColumn("RequiresAdminApproval", "signing_permissions");
        migrationBuilder.DropColumn("RequiresAdminApproval", "signing_jobs");
        migrationBuilder.DropColumn("ApprovedAt", "signing_jobs");

        migrationBuilder.CreateTable(
            name: "notification_acknowledgements",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                Source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                AcknowledgedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_notification_acknowledgements", x => new { x.UserId, x.Source, x.Key });
                table.ForeignKey("FK_notification_acknowledgements_users_UserId", x => x.UserId, "users", "Id",
                    onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex("IX_notification_acknowledgements_UserId", "notification_acknowledgements", "UserId");
        migrationBuilder.Sql("""
            INSERT INTO notification_acknowledgements ("UserId", "Source", "Key", "AcknowledgedAtUtc")
            SELECT "UserId", 'Health', "HealthCode", "ReadAt" FROM notifications
            WHERE "HealthCode" IS NOT NULL AND "ResolvedAt" IS NULL AND "ReadAt" IS NOT NULL;
            """);
        migrationBuilder.DropTable("notifications");
    }
}
