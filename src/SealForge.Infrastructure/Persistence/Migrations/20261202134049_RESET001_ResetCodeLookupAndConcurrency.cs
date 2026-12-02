using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RESET001_ResetCodeLookupAndConcurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CodeLookupHash",
                table: "password_reset_codes",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ConcurrencyToken",
                table: "password_reset_codes",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateIndex(
                name: "IX_password_reset_codes_CodeLookupHash",
                table: "password_reset_codes",
                column: "CodeLookupHash",
                unique: true,
                filter: "\"CodeLookupHash\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_password_reset_codes_CodeLookupHash",
                table: "password_reset_codes");

            migrationBuilder.DropColumn(
                name: "CodeLookupHash",
                table: "password_reset_codes");

            migrationBuilder.DropColumn(
                name: "ConcurrencyToken",
                table: "password_reset_codes");
        }
    }
}
