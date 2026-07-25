using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Services;

namespace SealForge.Tests;

public sealed class PostgreSqlBackupRestoreTests : IDisposable
{
    private readonly string _temporaryDirectory = Path.Combine(
        Path.GetTempPath(), $"sealforge-backup-tests-{Guid.NewGuid():N}");

    public PostgreSqlBackupRestoreTests()
    {
        Directory.CreateDirectory(_temporaryDirectory);
    }

    [Fact]
    public async Task CreateBackupAsync_UsesIsolatedPgDumpProcessAndDoesNotPutPasswordInArguments()
    {
        var runner = new RecordingProcessRunner(output: "dump-content");
        var service = CreateService(runner);

        await using var artifact = await service.CreateBackupAsync();

        Assert.NotNull(runner.StartInfo);
        Assert.Equal("pg_dump", runner.StartInfo!.FileName);
        Assert.False(runner.StartInfo.UseShellExecute);
        Assert.True(runner.StartInfo.RedirectStandardOutput);
        Assert.True(runner.StartInfo.RedirectStandardError);
        Assert.Contains("--format=custom", runner.StartInfo.ArgumentList);
        Assert.Contains("--file=-", runner.StartInfo.ArgumentList);
        Assert.Contains("--dbname", runner.StartInfo.ArgumentList);
        Assert.Contains("sealforge", runner.StartInfo.ArgumentList);
        Assert.DoesNotContain("super-secret", string.Join(' ', runner.StartInfo.ArgumentList));
        Assert.Equal("super-secret", runner.StartInfo.Environment["PGPASSWORD"]);
        Assert.Equal("dump-content"u8.Length, artifact.Length);
        Assert.EndsWith(".dump", artifact.FileName, StringComparison.OrdinalIgnoreCase);

        var path = artifact.FilePath;
        Assert.True(File.Exists(path));
        await artifact.DisposeAsync();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task CreateBackupAsync_DisablesInteractivePasswordPrompt()
    {
        var runner = new RecordingProcessRunner(output: "dump-content");
        var service = CreateService(runner);

        await using var artifact = await service.CreateBackupAsync();

        Assert.Contains("--no-password", runner.StartInfo!.ArgumentList);
    }

    [Fact]
    public async Task CreateBackupAsync_PgDumpExecutableMissing_UsesNpgsqlLogicalFallback()
    {
        var runner = new RecordingProcessRunner
        {
            Result = new ProcessExecutionResult(
                ExitCode: -1,
                StandardError: "pg_dump was not found",
                TimedOut: false,
                ExecutableNotFound: true)
        };
        var logicalBackupWriter = new RecordingLogicalBackupWriter("logical-dump");
        var service = CreateService(runner, logicalBackupWriter);

        await using var artifact = await service.CreateBackupAsync();

        Assert.Equal(1, logicalBackupWriter.CallCount);
        Assert.Equal("logical-dump"u8.Length, artifact.Length);
        await using var stream = artifact.OpenReadStream();
        using var reader = new StreamReader(stream);
        Assert.Equal("logical-dump", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task ExternalProcessRunner_MissingExecutable_SignalsLogicalFallback()
    {
        var runner = new ExternalProcessRunner();
        var missingExecutable = Path.Combine(_temporaryDirectory, "missing-pg-dump");
        var startInfo = new ProcessStartInfo
        {
            FileName = missingExecutable,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        var result = await runner.RunAsync(startInfo, Stream.Null);

        Assert.Equal(-1, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.True(result.ExecutableNotFound);
    }

    [Fact]
    public async Task CreateBackupAsync_TimeoutIsReportedAndTemporaryFileIsRemoved()
    {
        var runner = new RecordingProcessRunner
        {
            Result = new ProcessExecutionResult(ExitCode: -1, StandardError: "timeout", TimedOut: true)
        };
        var service = CreateService(runner);

        var exception = await Assert.ThrowsAsync<PostgreSqlBackupRestoreTimeoutException>(
            () => service.CreateBackupAsync());

        Assert.Contains("pg_dump", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_temporaryDirectory));
    }

    [Fact]
    public async Task RestoreAsync_UsesCleanExitOnErrorAndDeletesUploadedTemporaryFile()
    {
        string? temporaryRestorePath = null;
        var runner = new RecordingProcessRunner
        {
            OnRun = startInfo =>
            {
                temporaryRestorePath = startInfo.ArgumentList.Last();
                Assert.True(File.Exists(temporaryRestorePath));
                return new ProcessExecutionResult(0, string.Empty, TimedOut: false);
            }
        };
        var service = CreateService(runner);

        await using var input = new MemoryStream("dump-content"u8.ToArray());
        var result = await service.RestoreAsync(input, "manual-backup.dump");

        Assert.True(result.Succeeded);
        Assert.False(result.TimedOut);
        Assert.NotNull(runner.StartInfo);
        Assert.Equal("pg_restore", runner.StartInfo!.FileName);
        Assert.False(runner.StartInfo.UseShellExecute);
        Assert.Contains("--clean", runner.StartInfo.ArgumentList);
        Assert.Contains("--if-exists", runner.StartInfo.ArgumentList);
        Assert.Contains("--exit-on-error", runner.StartInfo.ArgumentList);
        Assert.Contains("--no-owner", runner.StartInfo.ArgumentList);
        Assert.Contains("--dbname", runner.StartInfo.ArgumentList);
        Assert.DoesNotContain("super-secret", string.Join(' ', runner.StartInfo.ArgumentList));
        Assert.NotNull(temporaryRestorePath);
        Assert.False(File.Exists(temporaryRestorePath));
    }

    [Fact]
    public async Task RestoreAsync_TimeoutReturnsFailedResultWithoutLeakingProcessError()
    {
        var runner = new RecordingProcessRunner
        {
            Result = new ProcessExecutionResult(ExitCode: -1, StandardError: "password=super-secret", TimedOut: true)
        };
        var service = CreateService(runner);

        await using var input = new MemoryStream("dump-content"u8.ToArray());
        var result = await service.RestoreAsync(input);

        Assert.False(result.Succeeded);
        Assert.True(result.TimedOut);
        Assert.DoesNotContain("super-secret", result.ErrorMessage ?? string.Empty);
    }

    private PostgreSqlBackupRestoreService CreateService(
        RecordingProcessRunner runner,
        IPostgreSqlLogicalBackupWriter? logicalBackupWriter = null)
    {
        var options = new PostgreSqlBackupRestoreOptions
        {
            ConnectionString = "Host=localhost;Port=5432;Database=sealforge;Username=postgres;Password=super-secret",
            PgDumpPath = "pg_dump",
            PgRestorePath = "pg_restore",
            CommandTimeoutSeconds = 30,
            TemporaryDirectory = _temporaryDirectory
        };

        return new PostgreSqlBackupRestoreService(
            options,
            runner,
            logicalBackupWriter ?? new RecordingLogicalBackupWriter(string.Empty),
            NullLogger<PostgreSqlBackupRestoreService>.Instance);
    }

    public void Dispose()
    {
        if (Directory.Exists(_temporaryDirectory))
            Directory.Delete(_temporaryDirectory, recursive: true);
    }

    private sealed class RecordingProcessRunner : IExternalProcessRunner
    {
        private readonly string? _output;

        public RecordingProcessRunner(string? output = null)
        {
            _output = output;
        }

        public ProcessStartInfo? StartInfo { get; private set; }
        public ProcessExecutionResult Result { get; set; } = new(0, string.Empty, TimedOut: false);
        public Func<ProcessStartInfo, ProcessExecutionResult>? OnRun { get; set; }

        public async Task<ProcessExecutionResult> RunAsync(
            ProcessStartInfo startInfo,
            Stream? standardOutputDestination,
            CancellationToken cancellationToken = default)
        {
            StartInfo = startInfo;
            if (standardOutputDestination is not null && _output is not null)
            {
                await using var writer = new StreamWriter(standardOutputDestination, leaveOpen: true);
                await writer.WriteAsync(_output);
                await writer.FlushAsync(cancellationToken);
                standardOutputDestination.Position = 0;
            }

            return OnRun?.Invoke(startInfo) ?? Result;
        }
    }

    private sealed class RecordingLogicalBackupWriter(string content) : IPostgreSqlLogicalBackupWriter
    {
        private readonly byte[] _content = System.Text.Encoding.UTF8.GetBytes(content);

        public int CallCount { get; private set; }

        public async Task WriteAsync(Stream destination, CancellationToken cancellationToken = default)
        {
            CallCount++;
            await destination.WriteAsync(_content.AsMemory(), cancellationToken);
        }
    }
}

public sealed class MaintenanceModeServiceTests
{
    [Fact]
    public void Enter_SetsMaintenanceStateUntilLeaseIsDisposed()
    {
        var service = new MaintenanceModeService();

        Assert.False(service.IsEnabled);
        using var lease = service.Enter("PostgreSQL restore");
        Assert.True(service.IsEnabled);
        Assert.Equal("PostgreSQL restore", service.Reason);
        Assert.NotNull(service.StartedAt);

        lease.Dispose();
        Assert.False(service.IsEnabled);
        Assert.Null(service.Reason);
        Assert.Null(service.StartedAt);
    }

    [Fact]
    public void Enter_RejectsConcurrentMaintenanceOperations()
    {
        var service = new MaintenanceModeService();
        using var lease = service.Enter("first restore");

        Assert.Throws<InvalidOperationException>(() => service.Enter("second restore"));
    }
}
