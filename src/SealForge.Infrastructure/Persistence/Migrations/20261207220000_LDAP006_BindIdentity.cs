using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Infrastructure.Persistence;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The field accepts DN, UPN, DOMAIN\account or a bare account name, so the
    /// persisted name is generalized from bind DN to bind identity.
    /// </summary>
    [DbContext(typeof(SealForgeDbContext))]
    [Migration("20261207220000_LDAP006_BindIdentity")]
    public partial class LDAP006_BindIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "LdapBindDn",
                table: "auth_realms",
                newName: "LdapBindIdentity");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "LdapBindIdentity",
                table: "auth_realms",
                newName: "LdapBindDn");
        }
    }
}
