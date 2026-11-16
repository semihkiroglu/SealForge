using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class APICLIENT001_AddApiClientOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerUserId",
                table: "api_clients",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_api_clients_OwnerUserId",
                table: "api_clients",
                column: "OwnerUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_api_clients_users_OwnerUserId",
                table: "api_clients",
                column: "OwnerUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_api_clients_users_OwnerUserId",
                table: "api_clients");

            migrationBuilder.DropIndex(
                name: "IX_api_clients_OwnerUserId",
                table: "api_clients");

            migrationBuilder.DropColumn(
                name: "OwnerUserId",
                table: "api_clients");
        }
    }
}
