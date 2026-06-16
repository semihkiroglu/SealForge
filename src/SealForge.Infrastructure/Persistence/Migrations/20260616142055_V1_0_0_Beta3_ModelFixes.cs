using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V1_0_0_Beta3_ModelFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset?>(
                name: "ArtifactExpiresAt",
                table: "signing_jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset?>(
                name: "DownloadedAt",
                table: "signing_jobs",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ArtifactExpiresAt",
                table: "signing_jobs");

            migrationBuilder.DropColumn(
                name: "DownloadedAt",
                table: "signing_jobs");
        }
    }
}
