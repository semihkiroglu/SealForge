using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SealForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UI009_AddSigningJobUserId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "UserId",
                table: "signing_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_signing_jobs_UserId",
                table: "signing_jobs",
                column: "UserId");

            // Preserve ownership for interactive jobs created before UserId was
            // introduced. API-client jobs have no ActorUserId and remain unowned.
            migrationBuilder.Sql(
                @"UPDATE signing_jobs AS jobs
                  SET ""UserId"" = submissions.""ActorUserId""
                  FROM (
                      SELECT DISTINCT ON (""JobId"")
                          ""JobId"",
                          ""ActorUserId""
                      FROM access_events
                      WHERE ""JobId"" IS NOT NULL
                        AND ""ActorUserId"" IS NOT NULL
                        AND ""EventType"" = 'JobSubmit'
                        AND ""Outcome"" = 'Success'
                      ORDER BY ""JobId"", ""OccurredAt"" ASC
                  ) AS submissions
                  WHERE jobs.""Id"" = submissions.""JobId""
                    AND jobs.""UserId"" IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_signing_jobs_UserId",
                table: "signing_jobs");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "signing_jobs");
        }
    }
}
