using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HARDENING001_KeyAccessStateUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ConcurrencyToken",
                table: "key_access_states",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // Older databases could contain duplicate rows because the unique
            // index did not exist. Keep a locked row when present, otherwise the
            // newest row; deleting the rest makes the unique index creatable
            // without dropping a fail-closed soft-lock.
            migrationBuilder.Sql(
                """
                DELETE FROM key_access_states
                WHERE "Id" IN (
                    SELECT "Id" FROM (
                        SELECT "Id",
                               ROW_NUMBER() OVER (
                                   PARTITION BY "KeyInstanceId"
                                   ORDER BY "IsLocked" DESC, "CreatedAt" DESC, "Id") AS row_number
                        FROM key_access_states
                    ) ranked
                    WHERE row_number > 1
                );
                UPDATE key_access_states SET "ConcurrencyToken" = gen_random_uuid();
                """);

            migrationBuilder.CreateIndex(
                name: "IX_key_access_states_KeyInstanceId",
                table: "key_access_states",
                column: "KeyInstanceId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_key_access_states_KeyInstanceId",
                table: "key_access_states");

            migrationBuilder.DropColumn(
                name: "ConcurrencyToken",
                table: "key_access_states");
        }
    }
}
