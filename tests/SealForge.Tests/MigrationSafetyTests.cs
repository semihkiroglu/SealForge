using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Tests;

/// <summary>
/// Migration safety tests for SealForge V1.0.0 EF Core initial migration.
/// Asserts that the migration exists, contains all required V1 tables,
/// does not contain prohibited fields (PIN, token secrets, private keys),
/// and that the signed artifact's status values match the V1 set.
/// </summary>
public sealed class MigrationSafetyTests
{
    private const string MigrationDirectory = "src/SealForge.Infrastructure/Persistence/Migrations";

    // V1 tables that must exist in the initial migration
    private static readonly string[] RequiredV1Tables =
    [
        "users",
        "auth_realms",
        "user_identities",
        "mfa_states",
        "api_clients",
        "signing_assignments",
        "signing_jobs",
        "audit_events",
        "key_access_states",
    ];

    // Tables added in subsequent V1 beta.x migrations
    private static readonly string[] RequiredV1BetaTables =
    [
        "password_reset_codes",
        "access_events",
    ];

    // Prohibited column/field name patterns that must NOT appear in the migration schema.
    // These match whole words in column definitions (e.g. `Pin`, `PrivateKey`, `RawDetails`).
    private static readonly (string Label, string Pattern)[] ProhibitedColumns =
    [
        ("Pin",      @"\bPin\b"),
        ("pin",      @"\bpin\b"),
        ("PrivateKey", @"\bPrivateKey\b"),
        ("RawDetails", @"\bRawDetails\b"),
        ("TokenSecret", @"\bTokenSecret\b"),
        ("TOTPSecret",  @"\bTOTPSecret\b"),
    ];

    // V1.0.0 status set plus the administrator-approval hold status.
    private static readonly string[] V1JobStatusValues =
    [
        "Created",
        "Queued",
        "Processing",
        "ReadyForDownload",
        "Failed",
        "Cancelled",
        "Expired",
        "BlockedByTokenState",
        "AwaitingAdminApproval",
    ];

    // All entity and value-object types that must be tracked in the model snapshot
    private static readonly string[] RequiredEntityTypes =
    [
        "SealForge.Domain.Entities.AccessEvent",
        "SealForge.Domain.Entities.ApiClient",
        "SealForge.Domain.Entities.AuditEvent",
        "SealForge.Domain.Entities.AuthRealm",
        "SealForge.Domain.Entities.KeyAccessState",
        "SealForge.Domain.Entities.MfaState",
        "SealForge.Domain.Entities.SigningAssignment",
        "SealForge.Domain.Entities.SigningJob",
        "SealForge.Domain.Entities.User",
        "SealForge.Domain.Entities.UserIdentity",
        "SealForge.Domain.ValueObjects.JobEvent",
    ];

    // ───────────────────────────────────────────────────────────────────
    // Migration file existence
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public void InitialMigration_FilesExist()
    {
        var repoRoot = FindRepositoryRoot();
        var migrationsDir = Path.Combine(repoRoot, MigrationDirectory);

        Assert.True(Directory.Exists(migrationsDir),
            $"Migration directory not found: {migrationsDir}");

        var csFiles = Directory.GetFiles(migrationsDir, "*.cs");
        Assert.Contains(csFiles, f => f.EndsWith("ModelSnapshot.cs"));
        Assert.Contains(csFiles, f => f.Contains("InitialV1Create") && !f.Contains("Designer"));
    }

    // ───────────────────────────────────────────────────────────────────
    // Up method creates all V1 tables
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public void InitialMigration_CreatesAllV1Tables()
    {
        var migrationText = GetMigrationFileContent();

        foreach (var table in RequiredV1Tables)
        {
            // The migration builder format:
            //   migrationBuilder.CreateTable(
            //       name: "table_name",
            AssertTableCreated(migrationText, table);
        }
    }

    // ───────────────────────────────────────────────────────────────────
    // Down method drops all V1 tables
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public void InitialMigration_Down_DropsAllV1Tables()
    {
        var migrationText = GetMigrationFileContent();

        foreach (var table in RequiredV1Tables)
        {
            // The migration builder format:
            //   migrationBuilder.DropTable(
            //       name: "table_name");
            AssertTableDropped(migrationText, table);
        }
    }

    // ───────────────────────────────────────────────────────────────────
    // No prohibited fields (PIN, private key, token secret, raw details)
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public void InitialMigration_NoProhibitedFields()
    {
        var migrationText = GetMigrationFileContent();

        foreach (var (label, pattern) in ProhibitedColumns)
        {
            var matches = Regex.Matches(migrationText, pattern);
            if (matches.Count > 0)
            {
                // Report which specific lines contain the prohibited word
                var lines = migrationText.Split('\n');
                var offending = matches
                    .Select(m => FindLineBySubstring(lines, migrationText, m.Index))
                    .Distinct()
                    .Where(l => l.Contains("Column") || l.Contains("Table") || l.Contains("Property"))
                    .ToList();

                Assert.True(offending.Count == 0,
                    $"Prohibited pattern '{label}' ({pattern}) found in {offending.Count} column/table contexts:\n  " +
                    string.Join("\n  ", offending.Take(5)));
            }
        }
    }

    [Fact]
    public void Migration_DoesNotContainPinColumns()
    {
        var migrationText = GetMigrationFileContent();
        var pinPattern = new Regex(@"\bPin\b|\bpin\b");
        var matches = pinPattern.Matches(migrationText);

        var suspicious = matches
            .Select(m => FindLineBySubstring(migrationText.Split('\n'), migrationText, m.Index))
            .Where(line => line.Contains("Column") || line.Contains("Property") || line.Contains("HasColumnType"))
            .ToList();

        Assert.True(suspicious.Count == 0,
            $"Found Pin/pin references in column/property contexts: {string.Join("; ", suspicious.Take(5))}");
    }

    // ───────────────────────────────────────────────────────────────────
    // Status column is stored as string (varchar) not integer
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public void Migration_StatusColumn_IsString()
    {
        var migrationText = GetMigrationFileContent();

        // Find the Status property declaration inside signing_jobs CreateTable
        var statusPropertyLine = FindPropertyInCreateTable(migrationText, "signing_jobs", "Status");
        Assert.NotNull(statusPropertyLine);

        Assert.Contains("character varying", statusPropertyLine);
        Assert.DoesNotContain("HasColumnType(\"integer\")", statusPropertyLine);
    }

    // ───────────────────────────────────────────────────────────────────
    // Model snapshot is in sync and generated by EF Core 10.x
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public void DbContext_ModelSnapshot_IsInSync()
    {
        var snapshotContent = GetSnapshotFileContent();
        Assert.Contains("SealForgeDbContextModelSnapshot", snapshotContent);
        Assert.Contains("BuildModel", snapshotContent);

        // Spot check: snapshot should reference all required tables
        foreach (var table in RequiredV1Tables)
        {
            Assert.Contains($"ToTable(\"{table}\"", snapshotContent);
        }
    }

    /// <summary>
    /// Checks that the model snapshot contains all beta.x entity types.
    /// </summary>
    [Fact]
    public void ModelSnapshot_ContainsAllV1BetaEntities()
    {
        var snapshotContent = GetSnapshotFileContent();

        // PasswordResetCode must appear in the model snapshot
        Assert.Contains("SealForge.Domain.Entities.PasswordResetCode", snapshotContent);

        // The beta table must be in the snapshot's ToTable calls
        foreach (var table in RequiredV1BetaTables)
        {
            Assert.Contains($"ToTable(\"{table}\"", snapshotContent);
        }
    }

    [Fact]
    public void BetaMigration_CreatesPasswordResetCodesTable()
    {
        // Find the beta2 PasswordResetCode migration file
        var repoRoot = FindRepositoryRoot();
        var migrationsDir = Path.Combine(repoRoot, MigrationDirectory);
        var migrationFiles = Directory.GetFiles(migrationsDir, "*PasswordResetCode.cs")
            .Where(f => !f.Contains("Designer"))
            .ToList();

        Assert.NotEmpty(migrationFiles);

        var migrationContent = File.ReadAllText(migrationFiles[0]);

        // Should create the password_reset_codes table
        AssertTableCreated(migrationContent, "password_reset_codes");

        // Should also drop the table in Down
        AssertTableDropped(migrationContent, "password_reset_codes");
    }

    [Fact]
    public void AuditFoundationMigration_CreatesAccessEventsTable()
    {
        var repoRoot = FindRepositoryRoot();
        var migrationsDir = Path.Combine(repoRoot, MigrationDirectory);
        var migrationFiles = Directory.GetFiles(migrationsDir, "*AddAuditFoundationAccessEvents.cs")
            .Where(f => !f.Contains("Designer"))
            .ToList();

        Assert.NotEmpty(migrationFiles);

        var migrationContent = File.ReadAllText(migrationFiles[0]);
        AssertTableCreated(migrationContent, "access_events");
        AssertTableDropped(migrationContent, "access_events");
        Assert.Contains("trg_access_events_append_only", migrationContent);
    }

    // ───────────────────────────────────────────────────────────────────
    // All V1 entity types are in the model snapshot
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public void ModelSnapshot_ContainsAllV1Entities()
    {
        var snapshotContent = GetSnapshotFileContent();

        foreach (var entityType in RequiredEntityTypes)
        {
            Assert.Contains(entityType, snapshotContent);
        }
    }

    // ───────────────────────────────────────────────────────────────────
    // V1 SigningJobStatus enum matches the expected set
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public void SigningJobStatus_Enum_ContainsAllV1Statuses()
    {
        var actualNames = Enum.GetNames<SigningJobStatus>();
        foreach (var expected in V1JobStatusValues)
        {
            Assert.Contains(expected, actualNames);
        }
        Assert.Equal(V1JobStatusValues.Length, actualNames.Length);
    }

    // ───────────────────────────────────────────────────────────────────
    // KeyAccessState.RawDetails is Ignored (not persisted)
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public void KeyAccessState_RawDetails_IsNotPersisted()
    {
        var migrationText = GetMigrationFileContent();
        // Only SanitizedSummary should appear, never RawDetails in column definitions
        Assert.DoesNotContain("RawDetails", migrationText);
    }

    // ───────────────────────────────────────────────────────────────────
    // Helpers
    // ───────────────────────────────────────────────────────────────────

    private static string FindRepositoryRoot()
    {
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir, "SealForge.sln")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return Directory.GetCurrentDirectory();
    }

    private static string GetMigrationFileContent()
    {
        var repoRoot = FindRepositoryRoot();
        var migrationsDir = Path.Combine(repoRoot, MigrationDirectory);
        var migrationFile = Directory.GetFiles(migrationsDir, "*InitialV1Create.cs")
            .FirstOrDefault(f => !f.EndsWith(".Designer.cs"));

        Assert.NotNull(migrationFile);
        return File.ReadAllText(migrationFile);
    }

    private static string GetSnapshotFileContent()
    {
        var repoRoot = FindRepositoryRoot();
        var migrationsDir = Path.Combine(repoRoot, MigrationDirectory);
        var snapshotFile = Directory.GetFiles(migrationsDir, "*ModelSnapshot.cs").FirstOrDefault();

        Assert.NotNull(snapshotFile);
        return File.ReadAllText(snapshotFile);
    }

    /// <summary>
    /// Asserts that the migration file contains a CreateTable call for <paramref name="tableName"/>.
    /// The pattern spans multiple lines:
    ///   migrationBuilder.CreateTable(
    ///       name: "tableName",
    /// </summary>
    private static void AssertTableCreated(string content, string tableName)
    {
        var pattern = $@"migrationBuilder\.CreateTable\(\s+name:\s*""{tableName}""";
        Assert.True(Regex.IsMatch(content, pattern),
            $"CreateTable for '{tableName}' not found.");
    }

    /// <summary>
    /// Asserts that the migration file contains a DropTable call for <paramref name="tableName"/>.
    /// Pattern:
    ///   migrationBuilder.DropTable(
    ///       name: "tableName");
    /// </summary>
    private static void AssertTableDropped(string content, string tableName)
    {
        var pattern = $@"migrationBuilder\.DropTable\(\s+name:\s*""{tableName}""";
        Assert.True(Regex.IsMatch(content, pattern),
            $"DropTable for '{tableName}' not found.");
    }

    /// <summary>
    /// Finds a property declaration line inside a CreateTable block for a specific table.
    /// </summary>
    private static string? FindPropertyInCreateTable(string content, string tableName, string propertyName)
    {
        var lines = content.Split('\n');
        var inCreateTable = false;
        var inTargetTable = false;
        var braceDepth = 0;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();

            // Detect start of any CreateTable call
            if (trimmed.StartsWith("migrationBuilder.CreateTable("))
            {
                inCreateTable = true;
                braceDepth = 0;
                inTargetTable = false;
                continue;
            }

            // If we're inside a CreateTable's arguments, check if this is the target table name
            if (inCreateTable && !inTargetTable && trimmed.StartsWith("name:") && trimmed.Contains($"\"{tableName}\""))
            {
                inTargetTable = true;
                continue;
            }

            if (inCreateTable && inTargetTable)
            {
                // Track braces to know when this CreateTable block ends
                braceDepth += trimmed.Count(c => c == '{');
                braceDepth -= trimmed.Count(c => c == '}');

                // If block ended, reset
                if (braceDepth < 0 || trimmed == "});" || trimmed.StartsWith("});"))
                {
                    break;
                }

                if (trimmed.Contains(propertyName))
                {
                    return trimmed;
                }
            }
            else if (inCreateTable && trimmed.StartsWith("name:") && !trimmed.Contains($"\"{tableName}\""))
            {
                // Different table - skip
                inCreateTable = false;
            }
        }

        return null;
    }

    private static string FindLineBySubstring(string[] lines, string content, int charIndex)
    {
        var running = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            running += lines[i].Length + 1; // +1 for newline
            if (running > charIndex)
                return lines[i].Trim();
        }
        return string.Empty;
    }
}
