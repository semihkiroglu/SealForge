using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Npgsql;
using SealForge.Application.Interfaces;

namespace SealForge.Infrastructure.Services;

/// <summary>
/// Configuration for the PostgreSQL logical backup/restore process calls.
/// </summary>
public sealed class PostgreSqlBackupRestoreOptions
{
    public string ConnectionString { get; init; } = string.Empty;
    public string PgDumpPath { get; init; } = "pg_dump";
    public string PgRestorePath { get; init; } = "pg_restore";
    public int CommandTimeoutSeconds { get; init; } = 1800;
    public string TemporaryDirectory { get; init; } = Path.Combine(Path.GetTempPath(), "sealforge-backups");
    public long MaxRestoreBytes { get; init; } = 4L * 1024 * 1024 * 1024;
}

/// <summary>
/// A temporary backup artifact. The file is deleted when the artifact is disposed.
/// </summary>
public sealed class PostgreSqlBackupArtifact : IAsyncDisposable
{
    private int _disposed;

    public PostgreSqlBackupArtifact(string filePath, string fileName, long length)
    {
        FilePath = filePath;
        FileName = fileName;
        Length = length;
    }

    public string FilePath { get; }
    public string FileName { get; }
    public long Length { get; }

    public Stream OpenReadStream()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        return new FileStream(
            FilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    public Stream OpenRead() => OpenReadStream();

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                File.Delete(FilePath);
            }
            catch (FileNotFoundException)
            {
                // Already cleaned up.
            }
            catch (DirectoryNotFoundException)
            {
                // The temporary directory was removed by the host.
            }
        }

        return ValueTask.CompletedTask;
    }
}

public sealed class PostgreSqlBackupRestoreTimeoutException : TimeoutException
{
    public PostgreSqlBackupRestoreTimeoutException(string message)
        : base(message)
    {
    }
}

public sealed class PostgreSqlBackupRestoreException : Exception
{
    public PostgreSqlBackupRestoreException(string message)
        : base(message)
    {
    }
}

public sealed record PostgreSqlRestoreResult(
    bool Succeeded,
    bool TimedOut,
    string? ErrorMessage = null)
{
    public bool Success => Succeeded;
}

/// <summary>
/// Executes pg_dump and pg_restore as isolated processes. Passwords are supplied
/// through PGPASSWORD and are never placed in the process argument list.
/// </summary>
public sealed class PostgreSqlBackupRestoreService
{
    private const int CopyBufferSize = 64 * 1024;
    private readonly PostgreSqlBackupRestoreOptions _options;
    private readonly IExternalProcessRunner _processRunner;
    private readonly IPostgreSqlLogicalBackupWriter _logicalBackupWriter;
    private readonly ILogger<PostgreSqlBackupRestoreService> _logger;

    public PostgreSqlBackupRestoreService(
        PostgreSqlBackupRestoreOptions options,
        IExternalProcessRunner processRunner,
        IPostgreSqlLogicalBackupWriter logicalBackupWriter,
        ILogger<PostgreSqlBackupRestoreService> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _logicalBackupWriter = logicalBackupWriter ?? throw new ArgumentNullException(nameof(logicalBackupWriter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (string.IsNullOrWhiteSpace(_options.ConnectionString))
            throw new ArgumentException("PostgreSQL connection string is required.", nameof(options));
        if (_options.CommandTimeoutSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Command timeout must be positive.");
        if (_options.MaxRestoreBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Maximum restore size must be positive.");
    }

    public PostgreSqlBackupRestoreOptions Options => _options;

    /// <summary>
    /// Runs pg_dump in custom format and returns a temporary .dump artifact.
    /// </summary>
    public async Task<PostgreSqlBackupArtifact> CreateBackupAsync(
        CancellationToken cancellationToken = default)
    {
        var filePath = CreateTemporaryPath(".dump");
        var fileName = $"sealforge-backup-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}Z.dump";

        try
        {
            await using var output = new FileStream(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.Read,
                CopyBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            RestrictFilePermissions(filePath);

            var result = await RunWithTimeoutAsync(
                BuildPgDumpStartInfo(),
                output,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (result.ExecutableNotFound)
            {
                _logger.LogWarning(
                    "pg_dump executable {Executable} was not found; using the Npgsql logical backup fallback. Captured stderr length: {StandardErrorLength}.",
                    _options.PgDumpPath,
                    result.StandardError.Length);
                await _logicalBackupWriter.WriteAsync(output, cancellationToken);
            }
            else if (result.TimedOut)
            {
                throw new PostgreSqlBackupRestoreTimeoutException(
                    $"pg_dump did not finish within {_options.CommandTimeoutSeconds} seconds.");
            }
            else if (result.ExitCode != 0)
            {
                _logger.LogWarning(
                    "pg_dump exited with code {ExitCode}. Captured stderr length: {StandardErrorLength}.",
                    result.ExitCode,
                    result.StandardError.Length);
                throw new PostgreSqlBackupRestoreException(
                    $"pg_dump failed with exit code {result.ExitCode}.");
            }

            await output.FlushAsync(cancellationToken);
            var length = output.Length;
            if (length == 0)
                throw new PostgreSqlBackupRestoreException("pg_dump returned an empty backup.");

            _logger.LogInformation(
                "PostgreSQL backup created at {BackupTimestamp} with {BackupProvider}; {BackupSizeBytes} bytes.",
                DateTimeOffset.UtcNow,
                result.ExecutableNotFound ? "Npgsql logical fallback" : "pg_dump",
                length);
            return new PostgreSqlBackupArtifact(filePath, fileName, length);
        }
        catch
        {
            DeleteTemporaryFile(filePath);
            throw;
        }
    }

    /// <summary>
    /// Streams an uploaded custom-format dump to a temporary file, restores it,
    /// and removes the uploaded file regardless of the process outcome.
    /// </summary>
    public async Task<PostgreSqlRestoreResult> RestoreAsync(
        Stream input,
        string? fileName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (!input.CanRead)
            throw new ArgumentException("Restore input must be readable.", nameof(input));

        if (input.CanSeek && input.Length > _options.MaxRestoreBytes)
        {
            return new PostgreSqlRestoreResult(
                Succeeded: false,
                TimedOut: false,
                ErrorMessage: "The restore file exceeds the configured maximum size.");
        }

        var restorePath = CreateTemporaryPath(".dump");
        try
        {
            await using (var uploadedFile = new FileStream(
                restorePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.Read,
                CopyBufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                RestrictFilePermissions(restorePath);
                await CopyWithLimitAsync(input, uploadedFile, _options.MaxRestoreBytes, cancellationToken);
                await uploadedFile.FlushAsync(cancellationToken);
            }

            var result = await RunWithTimeoutAsync(
                BuildPgRestoreStartInfo(restorePath),
                standardOutputDestination: null,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (result.TimedOut)
            {
                return new PostgreSqlRestoreResult(
                    Succeeded: false,
                    TimedOut: true,
                    ErrorMessage: $"pg_restore did not finish within {_options.CommandTimeoutSeconds} seconds.");
            }

            if (result.ExitCode != 0)
            {
                return new PostgreSqlRestoreResult(
                    Succeeded: false,
                    TimedOut: false,
                    ErrorMessage: $"pg_restore failed with exit code {result.ExitCode}.");
            }

            return new PostgreSqlRestoreResult(Succeeded: true, TimedOut: false);
        }
        catch (InvalidDataException ex)
        {
            return new PostgreSqlRestoreResult(
                Succeeded: false,
                TimedOut: false,
                ErrorMessage: ex.Message);
        }
        finally
        {
            DeleteTemporaryFile(restorePath);
        }
    }

    private async Task<ProcessExecutionResult> RunWithTimeoutAsync(
        ProcessStartInfo startInfo,
        Stream? standardOutputDestination,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.CommandTimeoutSeconds));

        try
        {
            return await _processRunner.RunAsync(
                startInfo,
                standardOutputDestination,
                timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "PostgreSQL process {Executable} exceeded the configured timeout of {TimeoutSeconds} seconds.",
                startInfo.FileName,
                _options.CommandTimeoutSeconds);
            return new ProcessExecutionResult(-1, string.Empty, TimedOut: true);
        }
    }

    private ProcessStartInfo BuildPgDumpStartInfo()
    {
        var startInfo = CreateProcessStartInfo(_options.PgDumpPath);
        startInfo.ArgumentList.Add("--format=custom");
        startInfo.ArgumentList.Add("--file=-");
        AddConnectionArguments(startInfo);
        return startInfo;
    }

    private ProcessStartInfo BuildPgRestoreStartInfo(string restorePath)
    {
        var startInfo = CreateProcessStartInfo(_options.PgRestorePath);
        startInfo.ArgumentList.Add("--clean");
        startInfo.ArgumentList.Add("--if-exists");
        startInfo.ArgumentList.Add("--exit-on-error");
        startInfo.ArgumentList.Add("--no-owner");
        AddConnectionArguments(startInfo);
        startInfo.ArgumentList.Add(restorePath);
        return startInfo;
    }

    private static ProcessStartInfo CreateProcessStartInfo(string executable)
    {
        return new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
    }

    private static void SetPasswordEnvironment(ProcessStartInfo startInfo, string? password)
    {
        if (!string.IsNullOrEmpty(password))
            startInfo.Environment["PGPASSWORD"] = password;
    }

    private void AddConnectionArguments(ProcessStartInfo startInfo)
    {
        var builder = new NpgsqlConnectionStringBuilder(_options.ConnectionString);
        var password = builder.Password;
        builder.Remove("Password");

        // Never let libpq prompt for a password in the background Web process.
        // PGPASSWORD is set below when the configured connection string has one.
        startInfo.ArgumentList.Add("--no-password");

        if (!string.IsNullOrWhiteSpace(builder.Host))
        {
            startInfo.ArgumentList.Add("--host");
            startInfo.ArgumentList.Add(builder.Host);
        }

        if (builder.Port > 0)
        {
            startInfo.ArgumentList.Add("--port");
            startInfo.ArgumentList.Add(builder.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(builder.Username))
        {
            startInfo.ArgumentList.Add("--username");
            startInfo.ArgumentList.Add(builder.Username);
        }

        startInfo.ArgumentList.Add("--dbname");
        startInfo.ArgumentList.Add(
            string.IsNullOrWhiteSpace(builder.Database)
                ? builder.ConnectionString
                : builder.Database);
        SetPasswordEnvironment(startInfo, password);
    }

    private string CreateTemporaryPath(string extension)
    {
        var directory = string.IsNullOrWhiteSpace(_options.TemporaryDirectory)
            ? Path.Combine(Path.GetTempPath(), "sealforge-backups")
            : _options.TemporaryDirectory;

        Directory.CreateDirectory(directory);
        RestrictDirectoryPermissions(directory);
        return Path.Combine(directory, $"sealforge-{Guid.NewGuid():N}{extension}");
    }

    private static void RestrictDirectoryPermissions(string directory)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void RestrictFilePermissions(string path)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static async Task CopyWithLimitAsync(
        Stream source,
        Stream destination,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[CopyBufferSize];
        long totalBytes = 0;
        int bytesRead;

        while ((bytesRead = await source.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            totalBytes += bytesRead;
            if (totalBytes > maxBytes)
                throw new InvalidDataException("The restore file exceeds the configured maximum size.");

            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
        }
    }

    private static void DeleteTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (FileNotFoundException)
        {
            // Already removed.
        }
        catch (DirectoryNotFoundException)
        {
            // The temporary directory was removed by the host.
        }
    }
}

/// <summary>
/// Default process runner used by the web application. It never invokes a shell,
/// drains both output streams, and kills the complete process tree on timeout.
/// </summary>
public sealed class ExternalProcessRunner : IExternalProcessRunner
{
    public async Task<ProcessExecutionResult> RunAsync(
        ProcessStartInfo startInfo,
        Stream? standardOutputDestination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        using var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        try
        {
            if (!process.Start())
                return new ProcessExecutionResult(-1, "The process could not be started.", TimedOut: false);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new ProcessExecutionResult(
                -1,
                ex.Message,
                TimedOut: false,
                ExecutableNotFound: ex.NativeErrorCode == 2);
        }
        catch (InvalidOperationException ex)
        {
            return new ProcessExecutionResult(-1, ex.Message, TimedOut: false);
        }

        var standardErrorTask = startInfo.RedirectStandardError
            ? process.StandardError.ReadToEndAsync()
            : Task.FromResult(string.Empty);
        var standardOutputTask = startInfo.RedirectStandardOutput
            ? process.StandardOutput.BaseStream.CopyToAsync(standardOutputDestination ?? Stream.Null)
            : Task.CompletedTask;

        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(standardErrorTask, standardOutputTask);
            return new ProcessExecutionResult(
                process.ExitCode,
                await standardErrorTask,
                TimedOut: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process exited while the timeout was being handled.
            }

            try
            {
                await process.WaitForExitAsync(CancellationToken.None);
            }
            catch (InvalidOperationException)
            {
                // The process was already gone.
            }

            try
            {
                await Task.WhenAll(standardErrorTask, standardOutputTask);
            }
            catch
            {
                // Pipe readers are best-effort after a forced process termination.
            }

            var standardError = standardErrorTask.IsCompletedSuccessfully
                ? standardErrorTask.Result
                : string.Empty;
            return new ProcessExecutionResult(-1, standardError, TimedOut: true);
        }
    }
}
