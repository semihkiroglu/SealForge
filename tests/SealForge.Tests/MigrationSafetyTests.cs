using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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
/// Upgrade-guard regression tests against real PostgreSQL containers:
/// a legacy signing deployment must be rejected with SEALFORGE_UPGRADE_REQUIRED
/// before any DDL or data change, a clean deployment must migrate to the
/// certificate-permission schema, and the new relational constraints must hold.
/// Requires Docker (Testcontainers).
/// </summary>
public sealed class MigrationSafetyTestsPostgreSql : IAsyncLifetime
{
    private const string LatestMigrationId = "20261013225127_CertificateSigningPermissions";

    // The migration the certificate-permission schema supersedes; migrating to it
    // rebuilds the exact legacy shape the guard protects.
    private const string PreviousMigrationId = "20260805130050_INFOFLOW003_AddSigningJobErrorCode";

    private const string LegacyAssignmentVariant = "legacy_signing_assignment_row";
    private const string LegacyRuntimeKeySlotVariant = "legacy_runtime_key_token_selected_slot";
    private const string LegacyRuntimeKeyPkcs11Variant = "legacy_runtime_key_pkcs11_extra_libs";
    private const string LegacyPendingJobVariant = "legacy_pending_signing_job";

    private readonly PostgreSqlContainer _container = PostgreSqlFixture.CreateContainer();
    private string _connectionString = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _connectionString = _container.GetConnectionString();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    // ───────────────────────────────────────────────────────────────────
    // Legacy deployments are rejected before any DDL, and nothing changes
    // ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(LegacyAssignmentVariant)]
    [InlineData(LegacyRuntimeKeySlotVariant)]
    [InlineData(LegacyRuntimeKeyPkcs11Variant)]
    [InlineData(LegacyPendingJobVariant)]
    public async Task LatestMigration_WithLegacySigningState_IsRejectedAndChangesNothing(string legacyVariant)
    {
        var legacyRowId = Guid.NewGuid();
        var legacyRowQuery = LegacyRowQuery(legacyVariant, legacyRowId);

        await MigrateToAsync(PreviousMigrationId);
        await SeedLegacyStateAsync(legacyVariant, legacyRowId);
        Assert.Equal(1, await ScalarAsync(legacyRowQuery));

        Exception thrown;
        await using (var db = CreateDbContext())
        {
            thrown = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
        }

        // The guard raises SEALFORGE_UPGRADE_REQUIRED (SQLSTATE P0001), which aborts
        // the whole migration transaction before any DDL runs.
        var postgres = FindPostgresException(thrown);
        Assert.NotNull(postgres);
        Assert.Equal("P0001", postgres!.SqlState);
        Assert.Contains("SEALFORGE_UPGRADE_REQUIRED", thrown.ToString());

        // Schema unchanged: obsolete table still present, new tables never created,
        // new job columns never added, new migration not recorded.
        Assert.Equal(1, await ScalarAsync($"SELECT (to_regclass('public.signing_assignments') IS NOT NULL)::int AS \"Value\""));
        Assert.Equal(1, await ScalarAsync($"SELECT (to_regclass('public.signing_permissions') IS NULL)::int AS \"Value\""));
        Assert.Equal(1, await ScalarAsync($"SELECT (to_regclass('public.registered_tokens') IS NULL)::int AS \"Value\""));
        Assert.Equal(1, await ScalarAsync($"SELECT (to_regclass('public.token_certificates') IS NULL)::int AS \"Value\""));
        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*)::int AS \"Value\" FROM information_schema.columns WHERE table_name = 'signing_jobs' AND column_name = 'RegisteredTokenId'"));
        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*)::int AS \"Value\" FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = {LatestMigrationId}"));
        Assert.Equal(0, await ScalarAsync($"SELECT COUNT(*)::int AS \"Value\" FROM runtime_configuration WHERE \"Key\" IN ('signing.timestamp_url', 'pkcs11.modules')"));

        // Seeded legacy data is intact, values included.
        Assert.Equal(1, await ScalarAsync(legacyRowQuery));
    }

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
    public async Task TimestampDefaultMigration_RemovesOnlyTheUntouchedSeedValue()
    {
        // Land on the schema that seeds the DigiCert URL, then let an operator
        // replace it: only the untouched seed may be deleted afterwards.
        await MigrateToAsync(LatestMigrationId);
        await ExecuteSqlAsync($"""
            UPDATE runtime_configuration
            SET "Value" = 'https://tsa.example.com/'
            WHERE "Key" = 'signing.timestamp_url'
            """);

        await MigrateToAsync(null);

        Assert.Equal(
            "https://tsa.example.com/",
            await ScalarStringAsync($"""SELECT "Value"::text FROM runtime_configuration WHERE "Key" = 'signing.timestamp_url'"""));
    }

    // ───────────────────────────────────────────────────────────────────
    // Relational constraints on the new schema
    // ───────────────────────────────────────────────────────────────────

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

    private async Task SeedLegacyStateAsync(string legacyVariant, Guid rowId)
    {
        switch (legacyVariant)
        {
            case LegacyAssignmentVariant:
                await ExecuteSqlAsync($"""
                    INSERT INTO signing_assignments ("Id", "Name", "CertificateThumbprint", "Enabled", "CreatedAt")
                    VALUES ({rowId}, 'legacy-assignment', 'LEGACY-THUMBPRINT', true, now())
                    """);
                break;
            case LegacyRuntimeKeySlotVariant:
                await ExecuteSqlAsync($"""
                    INSERT INTO runtime_configuration ("Id", "Key", "Value", "Description", "IsRuntimeModifiable", "CreatedAt", "UpdatedAt")
                    VALUES ({rowId}, 'token.selected_slot', '1', 'legacy slot selection', true, now(), now())
                    """);
                break;
            case LegacyRuntimeKeyPkcs11Variant:
                await ExecuteSqlAsync($"""
                    INSERT INTO runtime_configuration ("Id", "Key", "Value", "Description", "IsRuntimeModifiable", "CreatedAt", "UpdatedAt")
                    VALUES ({rowId}, 'pkcs11.extra_libs', '/opt/pkcs11/lib.so', 'legacy pkcs11 extra libs', true, now(), now())
                    """);
                break;
            case LegacyPendingJobVariant:
                await ExecuteSqlAsync($"""
                    INSERT INTO signing_jobs ("Id", "ExternalJobId", "FileName", "ArtifactType", "Status", "CreatedAt", "AttemptCount")
                    VALUES ({rowId}, 'LEGACY-JOB-1', 'legacy-input.bin', 'Pdf', 'Queued', now(), 0)
                    """);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(legacyVariant), legacyVariant, "Unknown legacy variant.");
        }
    }

    // Counts the seeded legacy row with its exact values; used before and after the
    // rejected migration to prove the data was not touched.
    private static FormattableString LegacyRowQuery(string legacyVariant, Guid rowId) => legacyVariant switch
    {
        LegacyAssignmentVariant =>
            $"SELECT COUNT(*)::int AS \"Value\" FROM signing_assignments WHERE \"Id\" = {rowId} AND \"Name\" = 'legacy-assignment' AND \"CertificateThumbprint\" = 'LEGACY-THUMBPRINT'",
        LegacyRuntimeKeySlotVariant =>
            $"SELECT COUNT(*)::int AS \"Value\" FROM runtime_configuration WHERE \"Id\" = {rowId} AND \"Key\" = 'token.selected_slot' AND \"Value\" = '1'",
        LegacyRuntimeKeyPkcs11Variant =>
            $"SELECT COUNT(*)::int AS \"Value\" FROM runtime_configuration WHERE \"Id\" = {rowId} AND \"Key\" = 'pkcs11.extra_libs' AND \"Value\" = '/opt/pkcs11/lib.so'",
        LegacyPendingJobVariant =>
            $"SELECT COUNT(*)::int AS \"Value\" FROM signing_jobs WHERE \"Id\" = {rowId} AND \"Status\" = 'Queued'",
        _ => throw new ArgumentOutOfRangeException(nameof(legacyVariant), legacyVariant, "Unknown legacy variant."),
    };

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

    private static PostgresException? FindPostgresException(Exception? exception)
    {
        for (; exception != null; exception = exception.InnerException)
        {
            if (exception is PostgresException postgres)
                return postgres;
        }
        return null;
    }
}
