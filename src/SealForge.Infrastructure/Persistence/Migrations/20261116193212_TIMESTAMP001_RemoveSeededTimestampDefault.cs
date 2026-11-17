using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Removes the legacy seeded timestamp authority default. The TSA is now an
    /// explicit operator decision: an unconfigured value blocks signing and is
    /// surfaced as a critical health issue once a token is registered.
    /// </summary>
    public partial class TIMESTAMP001_RemoveSeededTimestampDefault : Migration
    {
        private const string LegacySeededTimestampUrl = "https://timestamp.digicert.com";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Only the untouched seed value is removed. A value the operator
            // changed deliberately is never rewritten by this migration.
            migrationBuilder.Sql($"""
                DELETE FROM runtime_configuration
                WHERE "Key" = 'signing.timestamp_url'
                  AND "Value" = '{LegacySeededTimestampUrl}';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The removed seed is intentionally not restored: re-introducing a
            // default timestamp authority would silently re-enable a value the
            // operator never chose.
        }
    }
}
