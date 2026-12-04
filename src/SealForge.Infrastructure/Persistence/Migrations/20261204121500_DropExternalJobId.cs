using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Infrastructure.Persistence;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    [DbContext(typeof(SealForgeDbContext))]
    [Migration("20261204121500_DropExternalJobId")]
    public partial class DropExternalJobId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExternalJobId",
                table: "signing_jobs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Forward-only: the LEGACY001 shadow keeps this column present so
            // an old image remains safe during image rollback. Re-adding it
            // here would collide with that retained shadow.
        }
    }
}
