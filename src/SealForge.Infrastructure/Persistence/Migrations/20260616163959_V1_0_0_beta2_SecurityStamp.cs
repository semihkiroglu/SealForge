using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V1_0_0_beta2_SecurityStamp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Ensure pgcrypto is available for gen_random_bytes.
            // The official PostgreSQL container runs migrations as the database
            // owner, so this is safe for the supported Docker deployment.
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS pgcrypto");

            // Step 1: Add column as nullable so existing rows can be backfilled.
            migrationBuilder.AddColumn<string>(
                name: "security_stamp",
                table: "users",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true,
                defaultValue: null);

            // Step 2: Backfill existing rows with a cryptographically random stamp
            // using PostgreSQL's gen_random_bytes (from pgcrypto extension, available
            // by default on PostgreSQL 10+ via the built-in version).
            // The stamp is 32 random bytes encoded in base64 (44 chars).
            migrationBuilder.Sql(
                @"UPDATE ""users""
                  SET ""security_stamp"" =
                      encode(gen_random_bytes(32), 'base64')
                  WHERE ""security_stamp"" IS NULL");

            // Step 3: Make the column non-nullable now that all rows have a stamp.
            // Provide a default expression for any future inserts that bypass the
            // application layer (direct SQL inserts, migrations, etc.).
            // Note: The application layer always generates its own stamps; this
            // default is a safety net.
            migrationBuilder.AlterColumn<string>(
                name: "security_stamp",
                table: "users",
                type: "character varying(128)",
                maxLength: 128,
                nullable: false,
                defaultValueSql: "encode(gen_random_bytes(32), 'base64')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "security_stamp",
                table: "users");
        }
    }
}
