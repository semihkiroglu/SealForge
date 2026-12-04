using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Infrastructure.Persistence;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations;

/// <summary>
/// Certificate inventory refresh retires removed certificate identities without
/// deleting their permission or audit history. A reappearing fingerprint can be
/// reactivated with the same durable ID.
/// </summary>
[DbContext(typeof(SealForgeDbContext))]
[Migration("20261205090000_TOKEN002_CertificateRetirement")]
public partial class TOKEN002_CertificateRetirement : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "RetiredAt",
            table: "token_certificates",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "RetiredAt",
            table: "token_certificates");
    }
}
