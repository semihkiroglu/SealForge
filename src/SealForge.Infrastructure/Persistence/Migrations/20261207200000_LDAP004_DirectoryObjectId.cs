using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Infrastructure.Persistence;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Stores the directory's immutable object identifier (objectGUID or
    /// entryUUID) so DN/username renames can be matched to the same identity.
    /// </summary>
    [DbContext(typeof(SealForgeDbContext))]
    [Migration("20261207200000_LDAP004_DirectoryObjectId")]
    public partial class LDAP004_DirectoryObjectId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DirectoryObjectId",
                table: "user_identities",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_identities_AuthRealmId_DirectoryObjectId",
                table: "user_identities",
                columns: new[] { "AuthRealmId", "DirectoryObjectId" },
                unique: true,
                filter: "\"DirectoryObjectId\" IS NOT NULL AND \"DeletedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_user_identities_AuthRealmId_DirectoryObjectId",
                table: "user_identities");

            migrationBuilder.DropColumn(
                name: "DirectoryObjectId",
                table: "user_identities");
        }
    }
}
