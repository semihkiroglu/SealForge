using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace SealForge.Tests;

/// <summary>
/// Migration safety tests for SealForge V1.0.0 EF Core initial migration.
/// Asserts that the migration exists, contains all required V1 tables,
/// does not contain prohibited fields (PIN, token secrets, private keys),
/// and that the signed artifact's status values match the V1 set.
/// The model-snapshot assertions track the CURRENT schema, which the
/// 20261013225127_CertificateSigningPermissions migration moved from
/// signing_assignments to signing_permissions/registered_tokens/token_certificates.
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

    // Tables the CURRENT schema (model snapshot) must expose. The obsolete
    // signing_assignments table was renamed by 20261013225127_CertificateSigningPermissions
    // and must not come back in the snapshot.
    private static readonly string[] CurrentSchemaTables =
    [
        "users",
        "auth_realms",
        "user_identities",
        "mfa_states",
        "api_clients",
        "signing_permissions",
        "signing_jobs",
        "audit_events",
        "key_access_states",
        "registered_tokens",
        "token_certificates",
        "notifications",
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

    // The current persisted job status set.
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
        "AwaitingPin",
        "PendingApproval",
        "Rejected",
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
        "SealForge.Domain.Entities.RegisteredToken",
        "SealForge.Domain.Entities.SigningAssignment",
        "SealForge.Domain.Entities.SigningJob",
        "SealForge.Domain.Entities.TokenCertificate",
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

        // Spot check: snapshot should reference all current tables
        foreach (var table in CurrentSchemaTables)
        {
            Assert.Contains($"ToTable(\"{table}\"", snapshotContent);
        }

        // The pre-permissions schema is historic only; the snapshot must not
        // still map the obsolete signing_assignments table.
        Assert.DoesNotContain("ToTable(\"signing_assignments\"", snapshotContent);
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

/// <summary>
/// Contract test for the audit HTTP-metadata removal migration: historical
/// audit rows that still carry transport fields must be copied into
/// access_events before the audit_events columns are dropped. AccessEvent
/// keeps its own HTTP schema.
/// </summary>
public sealed class AuditHttpMetadataMigrationTests
{
    private const string MigrationDirectory = "src/SealForge.Infrastructure/Persistence/Migrations";

    [Fact]
    public void AuditHttpMetadataMigration_CopiesMetadataToAccessEventsBeforeDroppingColumns()
    {
        var migrations = typeof(SealForgeDbContext).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(Migration).IsAssignableFrom(type))
            .Select(type => Activator.CreateInstance(type) as Migration)
            .Where(migration => migration is not null)
            .Select(migration => migration!)
            .ToList();

        Assert.NotEmpty(migrations);

        var problems = migrations
            .Select(migration => (migration.GetType().Name,
                Problem: AuditHttpCopySql.ValidateOperations(migration.UpOperations)))
            .ToList();

        var validated = problems.Where(entry => entry.Problem is null).ToList();
        Assert.True(validated.Count > 0,
            "No migration copies audit HTTP metadata into access_events before dropping "
            + "audit_events Endpoint, HttpMethod and HttpStatus. Checked: "
            + string.Join("; ", problems.Select(entry => $"{entry.Name}: {entry.Problem}")));
    }

    [Fact]
    public void AuditHttpCopySql_AcceptsCopyOfAllThreeSourceColumns()
    {
        var sql = """
            INSERT INTO access_events ("Id", "Endpoint", "HttpMethod", "HttpStatus")
            SELECT a."Id", a."Endpoint", a."HttpMethod", a."HttpStatus"
            FROM audit_events AS a
            WHERE a."Endpoint" IS NOT NULL
               OR a."HttpMethod" IS NOT NULL
               OR a."HttpStatus" IS NOT NULL;
            """;

        Assert.Null(AuditHttpCopySql.FindProblem(sql));
    }

    [Fact]
    public void AuditHttpCopySql_RejectsNullAliasesForMetadataColumns()
    {
        var sql = """
            INSERT INTO access_events ("Endpoint", "HttpMethod", "HttpStatus")
            SELECT NULL AS "Endpoint", NULL AS "HttpMethod", NULL AS "HttpStatus"
            FROM audit_events;
            """;

        var problem = AuditHttpCopySql.FindProblem(sql);

        Assert.NotNull(problem);
        Assert.Contains("source column", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AuditHttpCopySql_RejectsCommentedOutCopy()
    {
        var sql = """
            -- INSERT INTO access_events ("Endpoint", "HttpMethod", "HttpStatus")
            -- SELECT "Endpoint", "HttpMethod", "HttpStatus" FROM audit_events;
            ALTER TABLE audit_events DROP COLUMN "Endpoint";
            """;

        Assert.NotNull(AuditHttpCopySql.FindProblem(sql));
        Assert.NotNull(AuditHttpCopySql.FindProblem(
            "/* INSERT INTO access_events (\"Endpoint\") SELECT \"Endpoint\" FROM audit_events; */"));

        // PostgreSQL block comments nest, so this whole INSERT stays commented out.
        var nested = """
            /* outer /* inner */
            INSERT INTO access_events ("Endpoint", "HttpMethod", "HttpStatus")
            SELECT "Endpoint", "HttpMethod", "HttpStatus" FROM audit_events;
            */
            SELECT 1;
            """;

        Assert.NotNull(AuditHttpCopySql.FindProblem(nested));
    }

    [Fact]
    public void AuditHttpCopySql_RejectsCopyAfterDropColumn()
    {
        var operations = new List<MigrationOperation>
        {
            new DropColumnOperation { Name = "Endpoint", Table = "audit_events" },
            new SqlOperation
            {
                Sql = """
                    INSERT INTO access_events ("Endpoint", "HttpMethod", "HttpStatus")
                    SELECT "Endpoint", "HttpMethod", "HttpStatus" FROM audit_events;
                    """,
            },
        };

        var problem = AuditHttpCopySql.ValidateOperations(operations);

        Assert.NotNull(problem);
        Assert.Contains("before", problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AccessEventSchema_RetainsHttpMetadataColumns()
    {
        var snapshotContent = GetSnapshotFileContent();
        var start = snapshotContent.IndexOf(
            "modelBuilder.Entity(\"SealForge.Domain.Entities.AccessEvent\"",
            StringComparison.Ordinal);
        Assert.True(start >= 0, "AccessEvent entity missing from the model snapshot.");

        var next = snapshotContent.IndexOf("modelBuilder.Entity(", start + 1, StringComparison.Ordinal);
        var block = next < 0 ? snapshotContent[start..] : snapshotContent[start..next];

        Assert.Contains("Property<string>(\"Endpoint\")", block, StringComparison.Ordinal);
        Assert.Contains("Property<string>(\"HttpMethod\")", block, StringComparison.Ordinal);
        Assert.Contains("Property<int?>(\"HttpStatus\")", block, StringComparison.Ordinal);
        Assert.Contains("ToTable(\"access_events\"", block, StringComparison.Ordinal);
    }

    private static string GetSnapshotFileContent()
    {
        var migrationsDir = Path.Combine(FindRepositoryRoot(), MigrationDirectory);
        var snapshotFile = Directory.GetFiles(migrationsDir, "*ModelSnapshot.cs").FirstOrDefault();
        Assert.NotNull(snapshotFile);
        return File.ReadAllText(snapshotFile);
    }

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
}

/// <summary>
/// Inspects executable EF migration operations, not migration source text: a
/// valid audit HTTP-metadata copy must be a SqlOperation whose target column
/// list names Endpoint, HttpMethod and HttpStatus and whose SELECT reads those
/// same columns from audit_events. SQL comments are ignored, and NULL aliases
/// are not accepted as source columns.
/// </summary>
internal static class AuditHttpCopySql
{
    internal static readonly string[] MetadataColumns = ["Endpoint", "HttpMethod", "HttpStatus"];

    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase;
    private const string FromAuditEventsPattern =
        @"\bFROM\s+(?:(?:""[^""]+""|[A-Za-z_][A-Za-z0-9_]*)\s*\.\s*)?""?audit_events""?";
    private const string InsertAccessEventsPattern =
        @"\bINSERT\s+INTO\s+(?:(?:""[^""]+""|[A-Za-z_][A-Za-z0-9_]*)\s*\.\s*)?""?access_events""?";

    /// <summary>
    /// Returns null when <paramref name="operations"/> copy all three metadata
    /// columns before any matching DropColumnOperation; otherwise a reason.
    /// </summary>
    public static string? ValidateOperations(IReadOnlyList<MigrationOperation> operations)
    {
        var copyIndex = -1;
        string? lastSqlProblem = null;

        for (var index = 0; index < operations.Count; index++)
        {
            if (operations[index] is not SqlOperation sqlOperation)
                continue;

            lastSqlProblem = FindProblem(sqlOperation.Sql);
            if (lastSqlProblem is null)
            {
                copyIndex = index;
                break;
            }
        }

        if (copyIndex < 0)
            return lastSqlProblem ?? "No SqlOperation inserts audit HTTP metadata into access_events.";

        var missing = new List<string>();
        foreach (var column in MetadataColumns)
        {
            var dropIndex = -1;
            for (var index = 0; index < operations.Count; index++)
            {
                if (operations[index] is DropColumnOperation drop
                    && string.Equals(drop.Table, "audit_events", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(drop.Name, column, StringComparison.OrdinalIgnoreCase))
                {
                    dropIndex = index;
                    break;
                }
            }

            if (dropIndex < 0)
                missing.Add(column);
            else if (dropIndex < copyIndex)
                return $"audit_events.{column} is dropped before the access_events copy.";
        }

        return missing.Count == 0
            ? null
            : $"DropColumnOperation for audit_events.{string.Join(", ", missing)} not found.";
    }

    /// <summary>
    /// Returns null when <paramref name="sql"/> is an INSERT INTO access_events
    /// with explicit target columns and a SELECT of those actual columns from
    /// audit_events. Comments are stripped first; NULL aliases are rejected.
    /// </summary>
    public static string? FindProblem(string sql)
    {
        var text = StripComments(sql);

        var insert = Regex.Match(text, InsertAccessEventsPattern, IgnoreCase);
        if (!insert.Success)
            return "No INSERT INTO access_events statement.";

        var statementEnd = text.IndexOf(';', insert.Index);
        var statement = statementEnd < 0 ? text[insert.Index..] : text[insert.Index..statementEnd];

        var select = Regex.Match(statement, @"\bSELECT\b", IgnoreCase);
        if (!select.Success)
            return "access_events insert has no SELECT.";

        var columnsPart = statement[insert.Length..select.Index];
        var open = columnsPart.IndexOf('(');
        var close = columnsPart.LastIndexOf(')');
        if (open < 0 || close <= open)
            return "access_events insert has no explicit target column list.";

        var targetColumns = ParseIdentifiers(columnsPart[(open + 1)..close]);
        foreach (var column in MetadataColumns)
        {
            if (!targetColumns.Contains(column, StringComparer.OrdinalIgnoreCase))
                return $"access_events insert target column list does not include {column}.";
        }

        var from = Regex.Match(statement, FromAuditEventsPattern, IgnoreCase);
        if (!from.Success || from.Index < select.Index)
            return "access_events copy does not select FROM audit_events.";

        var selectList = statement[(select.Index + select.Length)..from.Index];
        var expressions = SplitTopLevel(selectList);
        foreach (var column in MetadataColumns)
        {
            if (!expressions.Any(expression => IsSourceColumnReference(expression, column)))
                return $"access_events copy does not select audit_events.{column} as a source column.";
        }

        return null;
    }

    private static bool IsSourceColumnReference(string expression, string column)
    {
        var trimmed = expression.Trim();
        if (trimmed.Length == 0)
            return false;

        // Aliases and literals are not column references.
        if (Regex.IsMatch(trimmed, @"\b(NULL|AS)\b", IgnoreCase))
            return false;

        var pattern = @"^(?:(?:""[^""]+""|[A-Za-z_][A-Za-z0-9_]*)\s*\.\s*)?""?"
            + Regex.Escape(column) + @"""?$";
        return Regex.IsMatch(trimmed, pattern, IgnoreCase);
    }

    private static List<string> ParseIdentifiers(string list) =>
        Regex.Matches(list, @"""([^""]+)""|([A-Za-z_][A-Za-z0-9_]*)")
            .Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value)
            .ToList();

    private static List<string> SplitTopLevel(string list)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        var singleQuoted = false;
        var doubleQuoted = false;

        for (var index = 0; index < list.Length; index++)
        {
            var current = list[index];
            if (singleQuoted)
            {
                if (current == '\'')
                    singleQuoted = false;
                continue;
            }

            if (doubleQuoted)
            {
                if (current == '"')
                    doubleQuoted = false;
                continue;
            }

            switch (current)
            {
                case '\'':
                    singleQuoted = true;
                    break;
                case '"':
                    doubleQuoted = true;
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case ',' when depth == 0:
                    parts.Add(list[start..index]);
                    start = index + 1;
                    break;
            }
        }

        parts.Add(list[start..]);
        return parts;
    }

    /// <summary>
    /// Removes line and block SQL comments while preserving quoted literals.
    /// </summary>
    private static string StripComments(string sql)
    {
        var result = new System.Text.StringBuilder(sql.Length);
        var singleQuoted = false;
        var doubleQuoted = false;

        for (var index = 0; index < sql.Length; index++)
        {
            var current = sql[index];
            var next = index + 1 < sql.Length ? sql[index + 1] : '\0';

            if (singleQuoted)
            {
                result.Append(current);
                if (current == '\'')
                    singleQuoted = false;
                continue;
            }

            if (doubleQuoted)
            {
                result.Append(current);
                if (current == '"')
                    doubleQuoted = false;
                continue;
            }

            if (current == '\'')
            {
                singleQuoted = true;
                result.Append(current);
            }
            else if (current == '"')
            {
                doubleQuoted = true;
                result.Append(current);
            }
            else if (current == '-' && next == '-')
            {
                while (index < sql.Length && sql[index] != '\n')
                    index++;
                result.Append('\n');
            }
            else if (current == '/' && next == '*')
            {
                // PostgreSQL block comments nest, so track depth instead of
                // stopping at the first closing marker.
                var depth = 1;
                index += 2;
                while (index < sql.Length && depth > 0)
                {
                    if (sql[index] == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
                    {
                        depth++;
                        index += 2;
                    }
                    else if (sql[index] == '*' && index + 1 < sql.Length && sql[index + 1] == '/')
                    {
                        depth--;
                        index += 2;
                    }
                    else
                    {
                        index++;
                    }
                }
                index--;
                result.Append(' ');
            }
            else
            {
                result.Append(current);
            }
        }

        return result.ToString();
    }
}

/// <summary>
/// Migration regression tests against real PostgreSQL containers: a clean
/// deployment must migrate to the certificate-permission schema, and the new
/// relational constraints must hold. Requires Docker (Testcontainers).
/// </summary>
public sealed class MigrationSafetyTestsPostgreSql : IAsyncLifetime
{
    private const string LatestMigrationId = "20261130211911_TOKEN001_TokenOwnedSettings";
    private const string BeforeTokenOwnedSettingsMigrationId = "20261127210044_NUPKG001_InnerArtifactTypes";

    // The migration the certificate-permission schema supersedes; migrating to it
    // rebuilds the schema shape the certificate-permission migration upgrades from.
    private const string PreviousMigrationId = "20260805130050_INFOFLOW003_AddSigningJobErrorCode";

    // The last migration before audit HTTP metadata moves to access_events.
    private const string AuditHttpMetadataPreviousMigrationId = "20261124154350_REALMS001_ExplicitProviderAndName";

    private readonly PostgreSqlContainer _container = PostgreSqlFixture.CreateContainer();
    private string _connectionString = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _connectionString = _container.GetConnectionString();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    // ───────────────────────────────────────────────────────────────────
    // Clean upgrade succeeds and lands on the certificate-permission schema
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LatestMigration_OnCleanSigningState_SucceedsAndAddsCertificatePermissionSchema()
    {
        var finishedJobId = Guid.NewGuid();

        await MigrateToAsync(PreviousMigrationId);
        await ExecuteSqlAsync($"""
            INSERT INTO signing_jobs ("Id", "ExternalJobId", "FileName", "ArtifactType", "Status", "CreatedAt", "AttemptCount")
            VALUES ({finishedJobId}, 'CLEAN-JOB-1', 'finished-input.bin', 'Pdf', 'ReadyForDownload', now(), 0)
            """);

        await MigrateToAsync(null);

        Assert.Equal(1, await ScalarAsync($"SELECT (to_regclass('public.signing_permissions') IS NOT NULL)::int AS \"Value\""));
        Assert.Equal(1, await ScalarAsync($"SELECT (to_regclass('public.registered_tokens') IS NOT NULL)::int AS \"Value\""));
        Assert.Equal(1, await ScalarAsync($"SELECT (to_regclass('public.token_certificates') IS NOT NULL)::int AS \"Value\""));
        Assert.Equal(1, await ScalarAsync($"SELECT (to_regclass('public.signing_assignments') IS NULL)::int AS \"Value\""));

        // Rollback shadow: an older image can still read/write the legacy
        // display column, and rows created by this image get a non-null value.
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM information_schema.columns
            WHERE table_name = 'signing_jobs' AND column_name = 'ExternalJobId'
            """));
        var shadowJobId = Guid.NewGuid();
        await ExecuteSqlAsync($"""
            INSERT INTO signing_jobs
                ("Id", "FileName", "ArtifactType", "Status", "CreatedAt",
                 "AttemptCount", "RequiresAdminApproval", "NupkgInnerArtifactTypes")
            VALUES ({shadowJobId}, 'shadow.exe', 'Exe', 'Queued', now(), 0, false, 0)
            """);
        Assert.Equal(1, await ScalarAsync($"""
            SELECT CASE WHEN "ExternalJobId" IS NOT NULL THEN 1 ELSE 0 END AS "Value"
            FROM signing_jobs WHERE "Id" = {shadowJobId}
            """));

        // New signing_jobs ownership/certificate columns were added.
        Assert.Equal(4, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM information_schema.columns
            WHERE table_name = 'signing_jobs'
              AND column_name IN ('RegisteredTokenId', 'TokenCertificateId', 'PermissionRevision', 'CertificateFingerprint')
            """));

        // The additional PKCS#11 module setting exists; the timestamp authority
        // seed is removed by the later TIMESTAMP001 migration so that no TSA
        // default is applied without an explicit operator decision.
        Assert.Equal(1, await ScalarAsync($"SELECT COUNT(*)::int AS \"Value\" FROM runtime_configuration WHERE \"Key\" = 'pkcs11.modules'"));
        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*)::int AS \"Value\" FROM runtime_configuration WHERE \"Key\" = 'signing.timestamp_url'"));

        // The finished job's history row is retained with its status.
        Assert.Equal(1, await ScalarAsync($"SELECT COUNT(*)::int AS \"Value\" FROM signing_jobs WHERE \"Id\" = {finishedJobId} AND \"Status\" = 'ReadyForDownload'"));
    }

    [Fact]
    public async Task TokenOwnedSettingsMigration_RemovesLegacyGlobalSettingsAndAddsTokenColumns()
    {
        await MigrateToAsync(BeforeTokenOwnedSettingsMigrationId);
        await ExecuteSqlAsync($"""
            INSERT INTO runtime_configuration
                ("Id", "Key", "Value", "Description", "IsRuntimeModifiable", "CreatedAt", "UpdatedAt")
            VALUES
                (gen_random_uuid(), 'signing.timestamp_url', 'https://tsa.example.com/', 'legacy TSA', true, now(), now()),
                (gen_random_uuid(), 'token.pin_persist', 'true', 'legacy PIN persistence', true, now(), now())
            ON CONFLICT ("Key") DO UPDATE SET "Value" = EXCLUDED."Value"
            """);

        // No active registration exists, so the migration adopts nothing.
        await MigrateToAsync(null);

        Assert.Equal(0, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM runtime_configuration
            WHERE "Key" IN ('signing.timestamp_url', 'token.pin_persist')
            """));
        Assert.Equal(2, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM information_schema.columns
            WHERE table_name = 'registered_tokens'
              AND column_name IN ('TimestampUrl', 'PinPersist')
            """));
    }

    // ───────────────────────────────────────────────────────────────────
    // Relational constraints on the new schema
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ApprovalAndNotificationMigration_PreservesPinHoldsAndHealthReads_AndRollsBackSafely()
    {
        const string previous = "20261130211911_TOKEN001_TokenOwnedSettings";
        var heldId = Guid.NewGuid();
        var pendingId = Guid.NewGuid();
        var admin = new User("Notification migration", true);
        await MigrateToAsync(previous);
        await using (var db = CreateDbContext())
        {
            db.Users.Add(admin);
            await db.SaveChangesAsync();
        }
        await ExecuteSqlAsync($"""
            INSERT INTO signing_jobs ("Id", "ExternalJobId", "FileName", "ArtifactType", "Status", "CreatedAt")
            VALUES ({heldId}, 'held', 'held.exe', 'Exe', 'AwaitingAdminApproval', now());
            INSERT INTO notification_acknowledgements ("UserId", "Source", "Key", "AcknowledgedAtUtc")
            VALUES ({admin.Id}, 'Health', 'CRITICAL_MIGRATED', now());
            """);

        await MigrateToAsync(null);
        await using (var db = CreateDbContext())
        {
            var held = await db.SigningJobs.SingleAsync();
            Assert.Equal(SigningJobStatus.AwaitingPin, held.Status);
            Assert.False(held.RequiresAdminApproval);
            var notice = await db.Notifications.SingleAsync();
            Assert.Equal("CRITICAL_MIGRATED", notice.HealthCode);
            Assert.NotNull(notice.ReadAt);
            Assert.Null(notice.ResolvedAt);
        }
        await ExecuteSqlAsync($"""
            INSERT INTO signing_jobs ("Id", "FileName", "ArtifactType", "Status", "CreatedAt", "RequiresAdminApproval")
            VALUES ({pendingId}, 'pending.exe', 'Exe', 'PendingApproval', now(), true);
            """);
        await MigrateToAsync(previous);

        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM signing_jobs WHERE "Id" = {pendingId}
            AND "Status" = 'Cancelled' AND "CompletedAt" IS NOT NULL
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM signing_jobs WHERE "Id" = {heldId} AND "Status" = 'AwaitingAdminApproval'
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM notification_acknowledgements WHERE "UserId" = {admin.Id}
            AND "Key" = 'CRITICAL_MIGRATED'
            """));
    }

    [Fact]
    public async Task NewSchema_AllowsTwoCertificatesPerTokenAndTwoPrincipalsPerCertificate()
    {
        await MigrateToAsync(null);
        await using var db = CreateDbContext();

        var token = new RegisteredToken(1UL, "/usr/lib/softhsm/libsofthsm2.so", "Migration Token", "SERIAL-0001", "SoftHSM");
        db.RegisteredTokens.Add(token);
        await db.SaveChangesAsync();

        var certificateA = new TokenCertificate(token.Id, "Certificate A", CreateCertificateDer("CN=MigrationSafety A"), keyId: null);
        var certificateB = new TokenCertificate(token.Id, "Certificate B", CreateCertificateDer("CN=MigrationSafety B"), keyId: null);
        db.TokenCertificates.AddRange(certificateA, certificateB);

        var user = new User("Permission User");
        var apiClient = new ApiClient("Permission Client", "sfk_test_prefix", "key-hash-value");
        db.Users.Add(user);
        db.ApiClients.Add(apiClient);
        await db.SaveChangesAsync();

        var userPermission = new SigningAssignment("user permission");
        userPermission.Configure("user permission", user.Id, null, certificateA.Id, enabled: true);
        var clientPermission = new SigningAssignment("client permission");
        clientPermission.Configure("client permission", null, apiClient.Id, certificateA.Id, enabled: true);
        db.SigningAssignments.AddRange(userPermission, clientPermission);
        await db.SaveChangesAsync();

        Assert.Equal(2, await db.TokenCertificates.CountAsync(certificate => certificate.RegisteredTokenId == token.Id));
        Assert.Equal(2, await db.SigningAssignments.CountAsync(permission => permission.TokenCertificateId == certificateA.Id));
    }

    [Fact]
    public async Task NewSchema_RejectsDuplicatePrincipalCertificatePermission()
    {
        await MigrateToAsync(null);
        await using var db = CreateDbContext();

        var (token, certificate) = await SeedTokenWithCertificateAsync(db);
        var user = new User("Duplicate User");
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var first = new SigningAssignment("first permission");
        first.Configure("first permission", user.Id, null, certificate.Id, enabled: true);
        db.SigningAssignments.Add(first);
        await db.SaveChangesAsync();

        // Same principal + same certificate must violate the unique filtered index.
        var duplicate = new SigningAssignment("duplicate permission");
        duplicate.Configure("duplicate permission", user.Id, null, certificate.Id, enabled: true);
        db.SigningAssignments.Add(duplicate);

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task NewSchema_RejectsSecondActiveRegisteredToken()
    {
        await MigrateToAsync(null);
        await using var db = CreateDbContext();

        await SeedTokenWithCertificateAsync(db);

        var second = new RegisteredToken(2UL, "/usr/lib/softhsm/libsofthsm2.so", "Migration Token 2", "SERIAL-0002", "SoftHSM");
        db.RegisteredTokens.Add(second);

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    // ───────────────────────────────────────────────────────────────────
    // Audit HTTP metadata moves to access_events and returns on rollback
    // ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AuditHttpMetadataMigration_CopiesLegacyRowsAndRollsBack()
    {
        var endpointOnlyId = Guid.NewGuid();
        var methodOnlyId = Guid.NewGuid();
        var statusOnlyId = Guid.NewGuid();
        var noHttpMetadataId = Guid.NewGuid();

        await MigrateToAsync(AuditHttpMetadataPreviousMigrationId);
        await ExecuteSqlAsync($"""
            INSERT INTO audit_events ("Id", "Category", "EventType", "Outcome", "ActorType", "SourceIp", "ClientCorrelationId", "RequestId", "SanitizedData", "OccurredAt", "Endpoint", "HttpMethod", "HttpStatus")
            VALUES
                ({endpointOnlyId}, 'LegacyAudit', 'legacy.endpoint', 'Success', 'User', '10.0.0.1', 'corr-endpoint', 'req-endpoint', 'legacy data', now(), '/api/legacy-endpoint', NULL, NULL),
                ({methodOnlyId}, 'LegacyAudit', NULL, NULL, NULL, '10.0.0.2', 'corr-method', 'req-method', 'legacy data', now(), NULL, 'PATCH', NULL),
                ({statusOnlyId}, 'LegacyAudit', 'legacy.status', 'Failure', 'System', '10.0.0.3', 'corr-status', 'req-status', 'legacy data', now(), NULL, NULL, 503),
                ({noHttpMetadataId}, 'LegacyAudit', 'legacy.nohttp', 'Success', 'ApiClient', '10.0.0.4', 'corr-nohttp', 'req-nohttp', 'legacy data', now(), NULL, NULL, NULL)
            """);

        await MigrateToAsync(null);

        // Only the three rows with HTTP metadata are copied; the original IDs travel with them.
        Assert.Equal(3, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" IN ({endpointOnlyId}, {methodOnlyId}, {statusOnlyId}, {noHttpMetadataId})
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" = {endpointOnlyId}
              AND "Endpoint" = '/api/legacy-endpoint'
              AND "HttpMethod" IS NULL
              AND "HttpStatus" IS NULL
              AND "SourceIp" = '10.0.0.1'
              AND "ClientCorrelationId" = 'corr-endpoint'
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" = {methodOnlyId}
              AND "Endpoint" IS NULL
              AND "HttpMethod" = 'PATCH'
              AND "HttpStatus" IS NULL
              AND "EventType" = 'LegacyAudit'
              AND "Outcome" = 'Unknown'
              AND "ActorType" = 'Unknown'
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" = {statusOnlyId}
              AND "Endpoint" IS NULL
              AND "HttpMethod" IS NULL
              AND "HttpStatus" = 503
            """));

        // Audit rows stay, but the HTTP columns are gone.
        Assert.Equal(4, await ScalarAsync($"""SELECT COUNT(*)::int AS "Value" FROM audit_events"""));
        Assert.Equal(0, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM information_schema.columns
            WHERE table_name = 'audit_events'
              AND column_name IN ('Endpoint', 'HttpMethod', 'HttpStatus')
            """));

        await MigrateToAsync(AuditHttpMetadataPreviousMigrationId);

        // Rollback restores audit values from the copied events and keeps access rows untouched.
        Assert.Equal(3, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM information_schema.columns
            WHERE table_name = 'audit_events'
              AND column_name IN ('Endpoint', 'HttpMethod', 'HttpStatus')
            """));
        Assert.Equal(4, await ScalarAsync($"""SELECT COUNT(*)::int AS "Value" FROM audit_events"""));
        Assert.Equal(3, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" IN ({endpointOnlyId}, {methodOnlyId}, {statusOnlyId}, {noHttpMetadataId})
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM audit_events
            WHERE "Id" = {endpointOnlyId}
              AND "Endpoint" = '/api/legacy-endpoint'
              AND "HttpMethod" IS NULL
              AND "HttpStatus" IS NULL
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM audit_events
            WHERE "Id" = {methodOnlyId}
              AND "Endpoint" IS NULL
              AND "HttpMethod" = 'PATCH'
              AND "HttpStatus" IS NULL
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM audit_events
            WHERE "Id" = {statusOnlyId}
              AND "Endpoint" IS NULL
              AND "HttpMethod" IS NULL
              AND "HttpStatus" = 503
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM audit_events
            WHERE "Id" = {noHttpMetadataId}
              AND "Endpoint" IS NULL
              AND "HttpMethod" IS NULL
              AND "HttpStatus" IS NULL
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" = {methodOnlyId}
              AND "HttpMethod" = 'PATCH'
              AND "Outcome" = 'Unknown'
            """));

        // The rollback re-enabled the append-only trigger. The transaction keeps
        // an unexpected success from changing test data.
        await using (var db = CreateDbContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var rejection = await Assert.ThrowsAsync<PostgresException>(() =>
                db.Database.ExecuteSqlAsync($"""
                    UPDATE audit_events
                    SET "Outcome" = 'Tampered'
                    WHERE "Id" = {endpointOnlyId}
                    """));
            Assert.Equal("P0001", rejection.SqlState);
            Assert.Contains("audit_events is append-only: UPDATE is not permitted", rejection.MessageText);
            await transaction.RollbackAsync();
        }

        // Down -> Up must reuse the existing copied rows instead of failing on
        // PK_access_events or duplicating telemetry.
        await MigrateToAsync(null);

        Assert.Equal(3, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" IN ({endpointOnlyId}, {methodOnlyId}, {statusOnlyId}, {noHttpMetadataId})
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" = {endpointOnlyId}
              AND "Endpoint" = '/api/legacy-endpoint'
              AND "SourceIp" = '10.0.0.1'
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" = {methodOnlyId}
              AND "HttpMethod" = 'PATCH'
              AND "Outcome" = 'Unknown'
              AND "ActorType" = 'Unknown'
            """));
        Assert.Equal(1, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM access_events
            WHERE "Id" = {statusOnlyId}
              AND "HttpStatus" = 503
            """));
        Assert.Equal(4, await ScalarAsync($"""SELECT COUNT(*)::int AS "Value" FROM audit_events"""));
        Assert.Equal(0, await ScalarAsync($"""
            SELECT COUNT(*)::int AS "Value" FROM information_schema.columns
            WHERE table_name = 'audit_events'
              AND column_name IN ('Endpoint', 'HttpMethod', 'HttpStatus')
            """));
    }

    // ───────────────────────────────────────────────────────────────────
    // Helpers
    // ───────────────────────────────────────────────────────────────────

    private SealForgeDbContext CreateDbContext()
        => new(PostgreSqlFixture.CreateOptions(_connectionString));

    private async Task MigrateToAsync(string? targetMigrationId)
    {
        await using var db = CreateDbContext();
        if (targetMigrationId is null)
            await db.Database.MigrateAsync();
        else
            await db.GetService<IMigrator>().MigrateAsync(targetMigrationId);
    }

    private async Task ExecuteSqlAsync(FormattableString sql)
    {
        await using var db = CreateDbContext();
        await db.Database.ExecuteSqlAsync(sql);
    }

    private async Task<int> ScalarAsync(FormattableString sql)
    {
        await using var db = CreateDbContext();
        return await db.Database.SqlQuery<int>(sql).SingleAsync();
    }

    private async Task<string> ScalarStringAsync(FormattableString sql)
    {
        await using var db = CreateDbContext();
        return await db.Database.SqlQuery<string>(sql).SingleAsync();
    }

    private static async Task<(RegisteredToken Token, TokenCertificate Certificate)> SeedTokenWithCertificateAsync(SealForgeDbContext db)
    {
        var token = new RegisteredToken(1UL, "/usr/lib/softhsm/libsofthsm2.so", "Migration Token", "SERIAL-0001", "SoftHSM");
        db.RegisteredTokens.Add(token);
        await db.SaveChangesAsync();

        var certificate = new TokenCertificate(token.Id, "Certificate A", CreateCertificateDer("CN=MigrationSafety A"), keyId: null);
        db.TokenCertificates.Add(certificate);
        await db.SaveChangesAsync();

        return (token, certificate);
    }

    private static byte[] CreateCertificateDer(string subject)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return certificate.Export(X509ContentType.Cert);
    }
}
