using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class InitialSetupRestoreTests
{
    [Fact]
    public void ValidateBackupFile_RejectsMissingAndEmptyFiles()
    {
        var service = CreateService(new RecordingRestoreRunner());

        Assert.False(service.ValidateBackupFile(null, 100).IsValid);
        Assert.False(service.ValidateBackupFile("backup.sql", 0).IsValid);
    }

    [Fact]
    public void ValidateBackupFile_RejectsFilesAboveConfiguredLimit()
    {
        var configuration = new ConfigurationManager
        {
            ["Setup:MaxBackupSizeBytes"] = "1024"
        };
        var service = CreateService(new RecordingRestoreRunner(), configuration);

        var result = service.ValidateBackupFile("backup.sql", 1025);

        Assert.False(result.IsValid);
        Assert.Contains("maximum allowed size", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RestoreAsync_WhenDatabaseConnectionCheckTimesOut_ReturnsDatabaseUnavailableWithoutRunningPgRestore()
    {
        var runner = new RecordingRestoreRunner();
        var probe = new BlockingDatabaseConnectionProbe();
        var configuration = CreateConfiguration();
        configuration["Setup:DatabaseConnectionTimeoutSeconds"] = "1";
        var service = CreateService(runner, configuration, probe);
        await using var db = CreateDbContext();
        await using var backup = new MemoryStream(new byte[] { 1, 2, 3 });

        var result = await service.RestoreAsync(db, backup, "sealforge.sql", declaredFileSize: 3);

        Assert.False(result.Succeeded);
        Assert.Equal(RestoreBackupErrorCodes.DatabaseUnavailable, result.ErrorCode);
        Assert.Empty(runner.Calls);
        Assert.True(probe.WasCancelled);
    }

    [Fact]
    public async Task RestoreAsync_ValidatesArchiveBeforeRestoringAndMarksSetupComplete()
    {
        var runner = new RecordingRestoreRunner();
        var service = CreateService(runner);
        await using var db = CreateDbContext();
        await using var backup = new MemoryStream(new byte[] { 1, 2, 3, 4 });

        var result = await service.RestoreAsync(db, backup, "sealforge.sql", declaredFileSize: 4);

        Assert.True(result.Succeeded);
        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal("--list", runner.Calls[0].Arguments[0]);
        Assert.Contains("--single-transaction", runner.Calls[1].Arguments);
        Assert.Contains("--no-owner", runner.Calls[1].Arguments);
        Assert.False(File.Exists(runner.Calls[0].Arguments[^1]));
        Assert.True(await InitialSetupService.IsSetupCompletedAsync(db));
    }

    [Fact]
    public async Task RestoreAsync_InvalidArchive_DoesNotRunDestructiveRestore()
    {
        var runner = new RecordingRestoreRunner
        {
            ValidationResult = new PostgresRestoreCommandResult(1, string.Empty, "not a PostgreSQL archive")
        };
        var service = CreateService(runner);
        await using var db = CreateDbContext();
        await using var backup = new MemoryStream(new byte[] { 1, 2, 3 });

        var result = await service.RestoreAsync(db, backup, "invalid.sql", declaredFileSize: 3);

        Assert.False(result.Succeeded);
        Assert.Single(runner.Calls);
        Assert.Equal(RestoreBackupErrorCodes.InvalidFile, result.ErrorCode);
        Assert.Contains("not a PostgreSQL archive", result.PgRestoreOutput);
        Assert.False(await InitialSetupService.IsSetupCompletedAsync(db));
    }

    [Fact]
    public async Task RestoreAsync_RestoreFailure_LeavesSetupIncomplete()
    {
        var runner = new RecordingRestoreRunner
        {
            RestoreResult = new PostgresRestoreCommandResult(1, string.Empty, "restore failed")
        };
        var service = CreateService(runner);
        await using var db = CreateDbContext();
        await using var backup = new MemoryStream(new byte[] { 1, 2, 3 });

        var result = await service.RestoreAsync(db, backup, "broken.sql", declaredFileSize: 3);

        Assert.False(result.Succeeded);
        Assert.Equal(2, runner.Calls.Count);
        Assert.Equal(RestoreBackupErrorCodes.RestoreFailed, result.ErrorCode);
        Assert.Contains("restore failed", result.PgRestoreOutput);
        Assert.False(await InitialSetupService.IsSetupCompletedAsync(db));
    }

    [Fact]
    public async Task PostgresRestoreCommandRunner_UsesLibpqKeywordsAndKeepsPasswordOutOfArguments()
    {
        if (OperatingSystem.IsWindows())
            return;

        var runner = new PostgresRestoreCommandRunner();
        var result = await runner.RunAsync(
            "/bin/sh",
            new[]
            {
                "-c",
                "printf 'host=%s\\n' \"$PGHOST\"; printf 'port=%s\\n' \"$PGPORT\"; " +
                "printf 'user=%s\\n' \"$PGUSER\"; printf 'password=%s\\n' \"$PGPASSWORD\"; " +
                "printf 'database=%s\\n' \"$PGDATABASE\"; printf 'argument=%s\\n' \"$2\"",
                "restore-smoke",
                "--dbname",
                "Host=localhost;Port=5432;Database=sealforge;Username=test;Password=test"
            },
            CancellationToken.None);

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Contains("host=localhost", result.StandardOutput);
        Assert.Contains("port=5432", result.StandardOutput);
        Assert.Contains("user=test", result.StandardOutput);
        Assert.Contains("password=test", result.StandardOutput);
        Assert.Contains("database=sealforge", result.StandardOutput);
        Assert.Contains(
            "argument=host='localhost' port=5432 dbname='sealforge' user='test'",
            result.StandardOutput);
        Assert.DoesNotContain("Password=", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostgresRestoreCommandRunner_PostgreSqlUri_KeepsPasswordOutOfArguments()
    {
        if (OperatingSystem.IsWindows())
            return;

        const string password = "uri-secret";
        var runner = new PostgresRestoreCommandRunner();
        var result = await runner.RunAsync(
            "/bin/sh",
            new[]
            {
                "-c",
                "printf 'password=%s\\n' \"$PGPASSWORD\"; printf 'argument=%s\\n' \"$2\"",
                "restore-smoke",
                "--dbname",
                $"postgresql://restore-user:{password}@localhost:5432/sealforge?sslmode=require"
            },
            CancellationToken.None);

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Equal(
            $"password={password}\n" +
            "argument=postgresql://restore-user@localhost:5432/sealforge?sslmode=require\n",
            result.StandardOutput);
    }

    [Fact]
    public async Task PostgresRestoreCommandRunner_StopsAfterTimeoutAndReturnsExpectedError()
    {
        if (OperatingSystem.IsWindows())
            return;

        var runner = new PostgresRestoreCommandRunner(TimeSpan.FromMilliseconds(100));
        var stopwatch = Stopwatch.StartNew();

        var result = await runner.RunAsync(
            "/bin/sh",
            new[] { "-c", "sleep 30" },
            CancellationToken.None);

        stopwatch.Stop();
        Assert.False(result.Succeeded);
        Assert.True(result.TimedOut);
        Assert.Equal("Timeout expired", result.StandardError);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PostgresRestoreCommandRunner_PreservesPotentialShellPayloadAsSingleArgument()
    {
        if (OperatingSystem.IsWindows())
            return;

        var markerPath = Path.Combine(Path.GetTempPath(), $"sealforge-pg-restore-{Guid.NewGuid():N}");
        var filePath = $"backup.sql; touch {markerPath}";

        try
        {
            var runner = new PostgresRestoreCommandRunner();
            var result = await runner.RunAsync(
                "/bin/sh",
                new[] { "-c", "printf '%s' \"$1\"", "restore-smoke", filePath },
                CancellationToken.None);

            Assert.True(result.Succeeded, result.StandardError);
            Assert.Equal(filePath, result.StandardOutput);
            Assert.False(File.Exists(markerPath));
        }
        finally
        {
            if (File.Exists(markerPath))
                File.Delete(markerPath);
        }
    }

    [Fact]
    public async Task PostgresRestoreCommandRunner_CapturesOutputOnFailure()
    {
        if (OperatingSystem.IsWindows())
            return;

        var runner = new PostgresRestoreCommandRunner();
        var result = await runner.RunAsync(
            "/bin/sh",
            new[] { "-c", "printf 'restore stdout'; printf 'restore stderr' >&2; exit 7" },
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(7, result.ExitCode);
        Assert.Equal("restore stdout", result.StandardOutput);
        Assert.Equal("restore stderr", result.StandardError);
    }

    private static InitialSetupRestoreService CreateService(
        IPostgresRestoreCommandRunner runner,
        IConfiguration? configuration = null,
        IDatabaseConnectionProbe? databaseConnectionProbe = null)
    {
        configuration ??= CreateConfiguration();
        return new InitialSetupRestoreService(
            NullLogger<InitialSetupRestoreService>.Instance,
            configuration,
            runner,
            new InitialSetupRestoreCoordinator(),
            databaseConnectionProbe ?? new EfCoreDatabaseConnectionProbe(),
            CreateSetupService());
    }

    private static InitialSetupService CreateSetupService()
    {
        return new InitialSetupService(
            NullLogger<InitialSetupService>.Instance,
            new TestSecretProtector());
    }

    private sealed class TestSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string ciphertext) => ciphertext;
        public byte[] Protect(byte[] plaintext) => plaintext;
        public byte[] Unprotect(byte[] ciphertext) => ciphertext;
    }

    private static IConfiguration CreateConfiguration()
    {
        var configuration = new ConfigurationManager();
        configuration["ConnectionStrings:SealForgeDb"] =
            "Host=test;Database=sealforge;Username=test;Password=test";
        return configuration;
    }

    private static SealForgeDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new SealForgeDbContext(options);
    }

    private sealed class BlockingDatabaseConnectionProbe : IDatabaseConnectionProbe
    {
        public bool WasCancelled { get; private set; }

        public async Task<bool> CanConnectAsync(
            SealForgeDbContext db,
            CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                WasCancelled = true;
                throw;
            }

            return true;
        }
    }

    private sealed class RecordingRestoreRunner : IPostgresRestoreCommandRunner
    {
        public List<RestoreCall> Calls { get; } = new();
        public PostgresRestoreCommandResult ValidationResult { get; init; } =
            new(0, string.Empty, string.Empty);
        public PostgresRestoreCommandResult RestoreResult { get; init; } =
            new(0, string.Empty, string.Empty);

        public Task<PostgresRestoreCommandResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            Calls.Add(new RestoreCall(executablePath, arguments.ToArray()));
            return Task.FromResult(Calls.Count == 1 ? ValidationResult : RestoreResult);
        }
    }

    private sealed record RestoreCall(string ExecutablePath, IReadOnlyList<string> Arguments);
}
