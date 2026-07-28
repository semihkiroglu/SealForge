using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

/// <summary>
/// Runs a PostgreSQL custom-format restore during the initial setup flow.
/// The archive is validated with <c>pg_restore --list</c> before any database
/// objects are replaced. The actual restore runs in one transaction and uses
/// ArgumentList so the uploaded path cannot become a shell command.
/// </summary>
public sealed class InitialSetupRestoreService
{
    public const long DefaultMaxBackupSizeBytes = 1024L * 1024L * 1024L;
    public const int DefaultDatabaseConnectionTimeoutSeconds = 5;
    public const int DefaultPgRestoreTimeoutSeconds = 300;

    private readonly ILogger<InitialSetupRestoreService> _logger;
    private readonly IConfiguration _configuration;
    private readonly IPostgresRestoreCommandRunner _commandRunner;
    private readonly InitialSetupRestoreCoordinator _coordinator;
    private readonly IDatabaseConnectionProbe _databaseConnectionProbe;
    private readonly InitialSetupService _setupService;

    public InitialSetupRestoreService(
        ILogger<InitialSetupRestoreService> logger,
        IConfiguration configuration,
        IPostgresRestoreCommandRunner commandRunner,
        InitialSetupRestoreCoordinator coordinator,
        IDatabaseConnectionProbe databaseConnectionProbe,
        InitialSetupService setupService)
    {
        _logger = logger;
        _configuration = configuration;
        _commandRunner = commandRunner;
        _coordinator = coordinator;
        _databaseConnectionProbe = databaseConnectionProbe;
        _setupService = setupService;
    }

    /// <summary>
    /// Maximum accepted upload size. This is deliberately bounded before the
    /// browser stream is copied to disk. Override with
    /// Setup:MaxBackupSizeBytes when a deployment needs a different limit.
    /// </summary>
    public long MaxBackupSizeBytes
    {
        get
        {
            var configured = _configuration["Setup:MaxBackupSizeBytes"];
            return long.TryParse(configured, out var bytes) && bytes > 0
                ? bytes
                : DefaultMaxBackupSizeBytes;
        }
    }

    /// <summary>
    /// Maximum duration of each pg_restore subprocess invocation. Configure via
    /// Setup__PgRestoreTimeoutSeconds (environment) or Setup:PgRestoreTimeoutSeconds.
    /// </summary>
    public TimeSpan PgRestoreTimeout
    {
        get
        {
            var configured = _configuration["Setup:PgRestoreTimeoutSeconds"];
            return int.TryParse(configured, out var seconds) && seconds > 0
                ? TimeSpan.FromSeconds(seconds)
                : TimeSpan.FromSeconds(DefaultPgRestoreTimeoutSeconds);
        }
    }

    /// <summary>
    /// Upper bound for the PostgreSQL availability probe. Configure via
    /// Setup__DatabaseConnectionTimeoutSeconds (environment) or
    /// Setup:DatabaseConnectionTimeoutSeconds.
    /// </summary>
    public TimeSpan DatabaseConnectionTimeout
    {
        get
        {
            var configured = _configuration["Setup:DatabaseConnectionTimeoutSeconds"];
            return int.TryParse(configured, out var seconds) && seconds > 0
                ? TimeSpan.FromSeconds(seconds)
                : TimeSpan.FromSeconds(DefaultDatabaseConnectionTimeoutSeconds);
        }
    }

    /// <summary>
    /// Performs cheap metadata validation before opening the browser stream.
    /// Archive format validation is done by pg_restore itself with --list.
    /// </summary>
    public RestoreBackupValidation ValidateBackupFile(string? fileName, long fileSize)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return RestoreBackupValidation.Invalid("Please select a PostgreSQL backup file.");

        if (!string.Equals(Path.GetExtension(fileName), ".sql", StringComparison.OrdinalIgnoreCase))
            return RestoreBackupValidation.Invalid("The backup file must have a .sql extension.");

        if (fileSize <= 0)
            return RestoreBackupValidation.Invalid("The selected backup file is empty.");

        if (fileSize > MaxBackupSizeBytes)
        {
            return RestoreBackupValidation.Invalid(
                $"The backup file exceeds the maximum allowed size ({FormatBytes(MaxBackupSizeBytes)}).");
        }

        return RestoreBackupValidation.Valid();
    }

    /// <summary>
    /// Validates and restores a PostgreSQL custom/tar archive into the current
    /// database. SetupCompleted is forced to true after a successful restore so
    /// the setup wizard is not shown again.
    /// </summary>
    public async Task<RestoreBackupResult> RestoreAsync(
        SealForgeDbContext db,
        Stream backupStream,
        string fileName,
        string? setupCode = null,
        string? clientIp = null,
        long? declaredFileSize = null,
        CancellationToken cancellationToken = default)
    {
        if (backupStream is null)
        {
            return RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.InvalidFile,
                "Please select a PostgreSQL backup file.");
        }

        var metadataValidation = ValidateBackupFile(fileName, declaredFileSize ?? 1);
        if (!metadataValidation.IsValid)
        {
            return RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.InvalidFile,
                metadataValidation.ErrorMessage!);
        }

        if (!await _coordinator.TryEnterAsync(cancellationToken))
        {
            return RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.RestoreInProgress,
                "Another initial setup restore is already in progress.");
        }

        try
        {
            return await RestoreCoreAsync(db, backupStream, setupCode, clientIp, cancellationToken);
        }
        finally
        {
            _coordinator.Exit();
        }
    }

    private async Task<bool> CheckDatabaseConnectionAsync(
        SealForgeDbContext db,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DatabaseConnectionTimeout);

        try
        {
            return await _databaseConnectionProbe.CanConnectAsync(db, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "PostgreSQL connection check exceeded {TimeoutSeconds} seconds.",
                DatabaseConnectionTimeout.TotalSeconds);
            return false;
        }
    }

    private async Task<RestoreBackupResult> RestoreCoreAsync(
        SealForgeDbContext db,
        Stream backupStream,
        string? setupCode,
        string? clientIp,
        CancellationToken cancellationToken)
    {

        try
        {
            if (!await CheckDatabaseConnectionAsync(db, cancellationToken))
            {
                return RestoreBackupResult.Failure(
                    RestoreBackupErrorCodes.DatabaseUnavailable,
                    "PostgreSQL is not reachable. Start the database and try restoring the backup again.");
            }

            if (!await InitialSetupService.IsSetupRequiredAsync(db))
            {
                return RestoreBackupResult.Failure(
                    RestoreBackupErrorCodes.SetupAlreadyCompleted,
                    "Initial setup has already been completed. Database restore is no longer available.");
            }

            // Validate and consume the setup code AFTER the coordinator gate and
            // pre-checks. This ensures the code is only consumed when restore can proceed.
            // When no setup code is provided (e.g. UI flow where code was already validated),
            // skip validation — this path is already gated by setup-required checks.
            if (setupCode is not null)
            {
                var codeValidation = _setupService.ValidateAndConsumeSetupCode(setupCode, clientIp ?? "unknown");
                if (codeValidation != SetupCodeValidationResult.Success)
                {
                    return codeValidation switch
                    {
                        SetupCodeValidationResult.InvalidCode => RestoreBackupResult.Failure(
                            RestoreBackupErrorCodes.SetupCodeInvalid,
                            "The provided setup code is invalid."),
                        SetupCodeValidationResult.RateLimited => RestoreBackupResult.Failure(
                            RestoreBackupErrorCodes.SetupCodeRateLimited,
                            "Too many setup code attempts. Please wait and try again."),
                        SetupCodeValidationResult.NoCodePending => RestoreBackupResult.Failure(
                            RestoreBackupErrorCodes.SetupCodeExpired,
                            "No setup code is pending. Initial setup may already be completed."),
                        _ => RestoreBackupResult.Failure(
                            RestoreBackupErrorCodes.SetupCodeInvalid,
                            "Setup code validation failed.")
                    };
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PostgreSQL connection check failed before initial setup restore.");
            return RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.DatabaseUnavailable,
                "PostgreSQL is not reachable. Start the database and try restoring the backup again.");
        }

        // ASP.NET Core maps ConnectionStrings__SealForgeDb from the environment
        // to this configuration key. Prefer it so pg_restore targets the same
        // deployment database without hard-coded credentials.
        var connectionString = _configuration.GetConnectionString("SealForgeDb");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            try
            {
                connectionString = db.Database.GetDbConnection().ConnectionString;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read the PostgreSQL connection string for initial setup restore.");
            }
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.DatabaseUnavailable,
                "The PostgreSQL connection configuration is unavailable. Restore cannot continue.");
        }

        var temporaryBackupPath = Path.Combine(
            Path.GetTempPath(),
            $"sealforge-initial-restore-{Guid.NewGuid():N}.dump");

        try
        {
            var copiedBytes = await CopyBackupToTemporaryFileAsync(
                backupStream,
                temporaryBackupPath,
                cancellationToken);

            if (copiedBytes == 0)
            {
                return RestoreBackupResult.Failure(
                    RestoreBackupErrorCodes.InvalidFile,
                    "The selected backup file is empty.");
            }

            var pgRestorePath = GetConfiguredExecutablePath("Setup:PgRestorePath", "SEALFORGE_PG_RESTORE_PATH", "pg_restore");

            // --list parses the archive without changing the target database.
            var validation = await RunCommandWithTimeoutAsync(
                pgRestorePath,
                new[] { "--list", temporaryBackupPath },
                cancellationToken);
            if (validation.TimedOut)
            {
                return RestoreBackupResult.Failure(
                    RestoreBackupErrorCodes.RestoreTimeout,
                    $"pg_restore exceeded the configured timeout of {PgRestoreTimeout.TotalSeconds:0} seconds.",
                    SanitizeCommandOutput(validation, connectionString));
            }

            if (!validation.Succeeded)
            {
                return RestoreBackupResult.Failure(
                    RestoreBackupErrorCodes.InvalidFile,
                    "The backup file is invalid or is not a PostgreSQL archive.",
                    SanitizeCommandOutput(validation, connectionString));
            }

            // --single-transaction prevents a failed restore from leaving a
            // half-restored database. No owner/ACL metadata is trusted from the
            // uploaded archive, and --dbname targets the existing database.
            var restore = await RunCommandWithTimeoutAsync(
                pgRestorePath,
                new[]
                {
                    "--clean",
                    "--if-exists",
                    "--no-owner",
                    "--no-privileges",
                    "--exit-on-error",
                    "--single-transaction",
                    "--dbname",
                    connectionString,
                    temporaryBackupPath
                },
                cancellationToken);
            if (restore.TimedOut)
            {
                return RestoreBackupResult.Failure(
                    RestoreBackupErrorCodes.RestoreTimeout,
                    $"pg_restore exceeded the configured timeout of {PgRestoreTimeout.TotalSeconds:0} seconds.",
                    SanitizeCommandOutput(restore, connectionString));
            }

            if (!restore.Succeeded)
            {
                return RestoreBackupResult.Failure(
                    RestoreBackupErrorCodes.RestoreFailed,
                    "The backup could not be restored. The database was not marked as set up.",
                    SanitizeCommandOutput(restore, connectionString));
            }

            // pg_restore replaced the rows behind this DbContext. Clear any
            // tracked entities before reading/writing the setup marker.
            db.ChangeTracker.Clear();
            var setupCompleted = await db.RuntimeConfigurations
                .FirstOrDefaultAsync(rc => rc.Key == "SetupCompleted", cancellationToken);

            if (setupCompleted is null)
            {
                db.RuntimeConfigurations.Add(new RuntimeConfiguration(
                    "SetupCompleted",
                    "true",
                    "Indicates whether the initial setup flow has been completed."));
            }
            else
            {
                setupCompleted.SetValue("true");
            }

            await db.SaveChangesAsync(cancellationToken);
            return RestoreBackupResult.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (BackupTooLargeException ex)
        {
            return RestoreBackupResult.Failure(RestoreBackupErrorCodes.InvalidFile, ex.Message);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Could not stage the initial setup backup file.");
            return RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.InvalidFile,
                "The backup file could not be read. Try selecting it again.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during initial setup database restore.");
            return RestoreBackupResult.Failure(
                RestoreBackupErrorCodes.RestoreFailed,
                "The backup restore failed unexpectedly. You can return to the normal setup flow and start from scratch.");
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryBackupPath))
                    File.Delete(temporaryBackupPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not delete temporary initial setup backup file.");
            }
        }
    }

    private async Task<long> CopyBackupToTemporaryFileAsync(
        Stream source,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            useAsync: true);

        var buffer = new byte[64 * 1024];
        long totalBytes = 0;
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
                break;

            totalBytes += read;
            if (totalBytes > MaxBackupSizeBytes)
            {
                throw new BackupTooLargeException(
                    $"The backup file exceeds the maximum allowed size ({FormatBytes(MaxBackupSizeBytes)}).");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        await destination.FlushAsync(cancellationToken);
        return totalBytes;
    }

    private string GetConfiguredExecutablePath(string key, string environmentVariable, string fallback)
    {
        return _configuration[key]
            ?? Environment.GetEnvironmentVariable(environmentVariable)
            ?? fallback;
    }

    private async Task<PostgresRestoreCommandResult> RunCommandWithTimeoutAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PgRestoreTimeout);

        try
        {
            return await _commandRunner.RunAsync(executablePath, arguments, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new PostgresRestoreCommandResult(
                -1,
                string.Empty,
                "Timeout expired",
                TimedOut: true);
        }
    }

    private static string? SanitizeCommandOutput(
        PostgresRestoreCommandResult result,
        string connectionString)
    {
        var detail = string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput.Trim()
            : result.StandardError.Trim();

        // Do not echo credentials if PostgreSQL includes the dbname in an error.
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            detail = detail.Replace(connectionString, "[connection redacted]", StringComparison.Ordinal);
            try
            {
                var connectionBuilder = new NpgsqlConnectionStringBuilder(connectionString);
                if (!string.IsNullOrWhiteSpace(connectionBuilder.Password))
                    detail = detail.Replace(connectionBuilder.Password, "[password redacted]", StringComparison.Ordinal);
            }
            catch (ArgumentException)
            {
                // The provider's connection string parser is stricter than pg_restore.
                // The full connection string replacement above still protects the common case.
            }
        }

        if (detail.Length > 512)
            detail = detail[..512] + "...";

        return string.IsNullOrWhiteSpace(detail) ? null : detail;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024L * 1024L)
            return $"{bytes / (1024d * 1024d * 1024d):0.##} GB";
        if (bytes >= 1024L * 1024L)
            return $"{bytes / (1024d * 1024d):0.##} MB";
        return $"{bytes / 1024d:0.##} KB";
    }

    private sealed class BackupTooLargeException : IOException
    {
        public BackupTooLargeException(string message) : base(message)
        {
        }
    }
}

/// <summary>
/// Serializes destructive initial-setup restores inside one web application
/// instance. A concurrent request is rejected instead of running two pg_restore
/// processes against the same database.
/// </summary>
public sealed class InitialSetupRestoreCoordinator
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Task<bool> TryEnterAsync(CancellationToken cancellationToken) =>
        _gate.WaitAsync(0, cancellationToken);

    public void Exit() => _gate.Release();
}

public interface IPostgresRestoreCommandRunner
{
    Task<PostgresRestoreCommandResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken);
}

public sealed record PostgresRestoreCommandResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut = false)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Executes pg_restore without invoking a shell.
/// </summary>
public sealed class PostgresRestoreCommandRunner : IPostgresRestoreCommandRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly TimeSpan _timeout;

    public PostgresRestoreCommandRunner()
        : this(DefaultTimeout)
    {
    }

    public PostgresRestoreCommandRunner(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "The pg_restore timeout must be positive.");

        _timeout = timeout;
    }

    public async Task<PostgresRestoreCommandResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var argument in PrepareArguments(startInfo, arguments))
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                return new PostgresRestoreCommandResult(-1, "", "The PostgreSQL restore process could not be started.");

            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            return new PostgresRestoreCommandResult(
                process.ExitCode,
                await outputTask,
                await errorTask);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await TryKillAsync(process);
            return new PostgresRestoreCommandResult(-1, "", "Timeout expired", TimedOut: true);
        }
        catch (OperationCanceledException)
        {
            await TryKillAsync(process);
            throw;
        }
        catch (Exception ex)
        {
            await TryKillAsync(process);
            return new PostgresRestoreCommandResult(-1, "", ex.Message);
        }
    }

    private static async Task TryKillAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        catch
        {
            // The original process error is more useful to the caller.
        }
    }

    private static IReadOnlyList<string> PrepareArguments(
        ProcessStartInfo startInfo,
        IReadOnlyList<string> arguments)
    {
        var safeArguments = arguments.ToArray();

        for (var index = 0; index < safeArguments.Length; index++)
        {
            if (!string.Equals(safeArguments[index], "--dbname", StringComparison.Ordinal) ||
                index + 1 >= safeArguments.Length)
            {
                continue;
            }

            var connectionString = safeArguments[index + 1];
            try
            {
                var connectionBuilder = new NpgsqlConnectionStringBuilder(connectionString);
                if (!string.IsNullOrWhiteSpace(connectionBuilder.Password))
                {
                    // libpq reads PGPASSWORD for this invocation. Keep the password
                    // out of argv, where it would otherwise be visible in ps/proc.
                    startInfo.Environment["PGPASSWORD"] = connectionBuilder.Password;
                }

                // Supply libpq's standard environment variables explicitly so
                // pg_restore receives the same target as the application even
                // when the host process has conflicting PG* values.
                SetEnvironmentValue(startInfo, "PGHOST", connectionBuilder.Host);
                startInfo.Environment["PGPORT"] = connectionBuilder.Port.ToString(CultureInfo.InvariantCulture);
                SetEnvironmentValue(startInfo, "PGUSER", connectionBuilder.Username);
                SetEnvironmentValue(startInfo, "PGDATABASE", connectionBuilder.Database);

                // Npgsql accepts connection-string aliases such as Host and
                // Username, but libpq (used by pg_restore) requires its own
                // keywords. Rebuild the value with the libpq names and omit the
                // password because it is already in PGPASSWORD.
                safeArguments[index + 1] = ToLibpqConnectionString(connectionBuilder);
            }
            catch (ArgumentException)
            {
                // Npgsql does not parse PostgreSQL connection URIs. pg_restore
                // does, so preserve that format while moving its password out of
                // argv and into the process environment.
                if (TryPreparePostgreSqlUri(startInfo, connectionString, out var safeConnectionString))
                    safeArguments[index + 1] = safeConnectionString;
            }
        }

        return safeArguments;
    }

    private static bool TryPreparePostgreSqlUri(
        ProcessStartInfo startInfo,
        string connectionString,
        out string safeConnectionString)
    {
        safeConnectionString = connectionString;
        if (!Uri.TryCreate(connectionString, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "postgresql" && uri.Scheme != "postgres"))
        {
            return false;
        }

        var uriBuilder = new UriBuilder(uri);
        if (!string.IsNullOrEmpty(uriBuilder.Password))
        {
            startInfo.Environment["PGPASSWORD"] = Uri.UnescapeDataString(uriBuilder.Password);
            uriBuilder.Password = string.Empty;
        }

        safeConnectionString = uriBuilder.Uri.AbsoluteUri;
        return true;
    }

    private static void SetEnvironmentValue(ProcessStartInfo startInfo, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            startInfo.Environment[name] = value;
    }

    private static string ToLibpqConnectionString(NpgsqlConnectionStringBuilder connectionBuilder)
    {
        var parts = new List<string>
        {
            $"host={QuoteLibpqValue(connectionBuilder.Host)}",
            $"port={connectionBuilder.Port}",
            $"dbname={QuoteLibpqValue(connectionBuilder.Database)}",
            $"user={QuoteLibpqValue(connectionBuilder.Username)}"
        };

        if (connectionBuilder.SslMode != SslMode.Prefer)
        {
            var sslMode = connectionBuilder.SslMode switch
            {
                SslMode.Disable => "disable",
                SslMode.Allow => "allow",
                SslMode.Require => "require",
                SslMode.VerifyCA => "verify-ca",
                SslMode.VerifyFull => "verify-full",
                _ => "prefer"
            };
            parts.Add($"sslmode={sslMode}");
        }

        return string.Join(' ', parts);
    }

    private static string QuoteLibpqValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "''";

        return $"'{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)}'";
    }
}

public sealed record RestoreBackupValidation(bool IsValid, string? ErrorMessage)
{
    public static RestoreBackupValidation Valid() => new(true, null);
    public static RestoreBackupValidation Invalid(string message) => new(false, message);
}

public static class RestoreBackupErrorCodes
{
    public const string InvalidFile = "invalid_file";
    public const string DatabaseUnavailable = "database_unavailable";
    public const string SetupAlreadyCompleted = "setup_already_completed";
    public const string RestoreInProgress = "restore_in_progress";
    public const string RestoreFailed = "restore_failed";
    public const string RestoreTimeout = "restore_timeout";
    public const string SetupCodeMissing = "setup_code_missing";
    public const string SetupCodeInvalid = "setup_code_invalid";
    public const string SetupCodeRateLimited = "setup_code_rate_limited";
    public const string SetupCodeExpired = "setup_code_expired";
}

public sealed record RestoreBackupResult(
    bool Succeeded,
    string? ErrorCode,
    string? ErrorMessage,
    string? PgRestoreOutput)
{
    public static RestoreBackupResult Success() => new(true, null, null, null);

    public static RestoreBackupResult Failure(
        string errorCode,
        string message,
        string? pgRestoreOutput = null) =>
        new(false, errorCode, message, pgRestoreOutput);
}
