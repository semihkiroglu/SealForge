using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Infrastructure.Persistence;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Adds the single-job PIN usage policy. Existing registrations default to
    /// worker-session use (persist=false, single-use=false).
    /// </summary>
    [DbContext(typeof(SealForgeDbContext))]
    [Migration("20261207190000_TOKEN003_PinSingleUse")]
    public partial class TOKEN003_PinSingleUse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PinSingleUse",
                table: "registered_tokens",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PinSingleUse",
                table: "registered_tokens");
        }
    }
}
