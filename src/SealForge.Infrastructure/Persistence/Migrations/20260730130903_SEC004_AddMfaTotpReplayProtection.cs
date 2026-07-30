using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SEC004_AddMfaTotpReplayProtection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "LastAcceptedReplayStateVersion",
                table: "mfa_states",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LastAcceptedTimeStep",
                table: "mfa_states",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReplayStateVersion",
                table: "mfa_states",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastAcceptedReplayStateVersion",
                table: "mfa_states");

            migrationBuilder.DropColumn(
                name: "LastAcceptedTimeStep",
                table: "mfa_states");

            migrationBuilder.DropColumn(
                name: "ReplayStateVersion",
                table: "mfa_states");
        }
    }
}
