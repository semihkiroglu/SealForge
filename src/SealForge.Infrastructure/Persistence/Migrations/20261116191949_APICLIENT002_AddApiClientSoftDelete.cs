using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class APICLIENT002_AddApiClientSoftDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAt",
                table: "api_clients",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_api_clients_DeletedAt",
                table: "api_clients",
                column: "DeletedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_api_clients_DeletedAt",
                table: "api_clients");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "api_clients");
        }
    }
}
