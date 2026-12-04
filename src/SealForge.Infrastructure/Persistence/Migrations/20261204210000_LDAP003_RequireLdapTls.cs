using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Infrastructure.Persistence;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations;

/// <summary>
/// New and existing LDAP realms require TLS. Port 636 uses LDAPS; other ports
/// use StartTLS before any basic bind. The column defaults to true so an
/// upgrade cannot silently keep a cleartext realm.
/// </summary>
[DbContext(typeof(SealForgeDbContext))]
[Migration("20261204210000_LDAP003_RequireLdapTls")]
public partial class LDAP003_RequireLdapTls : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Idempotent because Down is forward-only and deliberately keeps the
        // column: a later Up after a downgrade must not fail on a duplicate.
        migrationBuilder.Sql(
            """
            ALTER TABLE auth_realms
                ADD COLUMN IF NOT EXISTS "LdapUseTls" boolean
                NOT NULL DEFAULT true;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Forward-only security column: an older image ignores the extra column.
        // Dropping it would silently restore cleartext LDAP after a rollback.
    }
}
