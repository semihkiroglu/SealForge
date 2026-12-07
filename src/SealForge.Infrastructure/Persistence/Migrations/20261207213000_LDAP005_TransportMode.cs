using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Infrastructure.Persistence;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Replaces the TLS bool with an explicit LDAPS/StartTLS/Insecure mode.
    /// Existing port-636 realms become LDAPS; other TLS realms become StartTLS;
    /// non-TLS realms become the explicit Insecure mode.
    /// </summary>
    [DbContext(typeof(SealForgeDbContext))]
    [Migration("20261207213000_LDAP005_TransportMode")]
    public partial class LDAP005_TransportMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LdapTransportMode",
                table: "auth_realms",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Ldaps");

            migrationBuilder.Sql(
                """
                UPDATE auth_realms
                SET "LdapTransportMode" = CASE
                    WHEN "LdapPort" = 636 THEN 'Ldaps'
                    WHEN "LdapUseTls" THEN 'StartTls'
                    ELSE 'Insecure'
                END;
                """);

            migrationBuilder.DropColumn(
                name: "LdapUseTls",
                table: "auth_realms");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "LdapUseTls",
                table: "auth_realms",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.Sql(
                """
                UPDATE auth_realms
                SET "LdapUseTls" = "LdapTransportMode" IN ('Ldaps', 'StartTls');
                """);

            migrationBuilder.DropColumn(
                name: "LdapTransportMode",
                table: "auth_realms");
        }
    }
}
