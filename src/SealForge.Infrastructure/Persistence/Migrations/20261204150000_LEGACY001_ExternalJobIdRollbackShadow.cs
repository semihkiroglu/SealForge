using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Infrastructure.Persistence;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations;

/// <summary>
/// Rollback compatibility only. The application identity remains the job Guid;
/// this database-only shadow lets an older image (which still reads/writes the
/// legacy display column) start against the new schema. New images ignore it;
/// the default gives rows created by the new image a non-null legacy value.
/// </summary>
[DbContext(typeof(SealForgeDbContext))]
[Migration("20261204150000_LEGACY001_ExternalJobIdRollbackShadow")]
public partial class LEGACY001_ExternalJobIdRollbackShadow : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE signing_jobs
                ADD COLUMN IF NOT EXISTS "ExternalJobId" character varying(255)
                NOT NULL DEFAULT (gen_random_uuid()::text);
            ALTER TABLE signing_jobs
                ALTER COLUMN "ExternalJobId" SET DEFAULT (gen_random_uuid()::text);
            UPDATE signing_jobs
                SET "ExternalJobId" = gen_random_uuid()::text
                WHERE "ExternalJobId" IS NULL OR "ExternalJobId" = '';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Forward-only column retention: keep the shadow so a downgrade cannot
        // make the prior image unsafe. A deliberate removal needs its own
        // migration.
    }
}
