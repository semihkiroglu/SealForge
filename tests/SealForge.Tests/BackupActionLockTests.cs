using System.Diagnostics;
using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Services;
using BackupPage = SealForge.Web.Components.Pages.Admin.Backup.Index;

namespace SealForge.Tests;

public sealed class BackupActionLockTests
{
    [Fact]
    public async Task Restore_DuplicateConfirmationCannotReleaseTheActiveRestoreOrReplayItAfterSuccess()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal());
        var audit = new HeldRestoreAudit();
        var runner = new NeverExternalRunner();
        var directory = Path.Combine(Path.GetTempPath(), $"backup-action-lock-{Guid.NewGuid():N}");
        context.Services.AddSingleton<IAuditService>(audit);
        context.Services.AddSingleton<MaintenanceModeService>();
        context.Services.AddSingleton(new PostgreSqlBackupRestoreService(
            new PostgreSqlBackupRestoreOptions
            {
                ConnectionString = "Host=localhost;Database=synthetic;Username=fixture",
                TemporaryDirectory = directory
            }, runner, new NoLogicalBackup(), NullLogger<PostgreSqlBackupRestoreService>.Instance));
        var cut = context.Render<BackupPage>();
        Set(cut, "SelectedFile", new FixtureFile());
        Set(cut, "ShowRestoreConfirmation", true);
        cut.Render();
        var confirm = cut.FindComponents<MudButton>().Single(button =>
            button.Find("span.mud-button-label").TextContent.Trim() == "Confirm Restore").Instance;
        var first = cut.InvokeAsync(() => confirm.OnClick.InvokeAsync());
        await audit.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await cut.InvokeAsync(() => confirm.OnClick.InvokeAsync());
            Assert.True((bool)typeof(BackupPage).GetField("IsBusy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cut.Instance)!);
            Assert.DoesNotContain("Maintenance mode is already active", cut.Markup);
        }
        finally
        {
            audit.Release.TrySetResult();
            await first;
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }

        Assert.Contains("PostgreSQL restore completed successfully.", cut.Markup);
        await cut.InvokeAsync(() => confirm.OnClick.InvokeAsync());
        Assert.Equal(1, runner.Calls);
        Assert.False((bool)typeof(BackupPage).GetField("IsBusy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cut.Instance)!);
    }

    private static void Set(IRenderedComponent<BackupPage> cut, string name, object value)
        => typeof(BackupPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(cut.Instance, value);

    private sealed class HeldRestoreAudit : IAuditService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task RecordAuditAsync(AuditRecord record, CancellationToken cancellationToken = default)
        {
            if (record.EventType == AuditEventTypes.PostgreSqlRestoreStarted)
            {
                Started.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
        }
        public Task RecordAccessAsync(AccessRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NeverExternalRunner : IExternalProcessRunner
    {
        public int Calls { get; private set; }
        public Task<ProcessExecutionResult> RunAsync(ProcessStartInfo startInfo, Stream? output, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ProcessExecutionResult(0, string.Empty, false));
        }
    }

    private sealed class NoLogicalBackup : IPostgreSqlLogicalBackupWriter
    {
        public Task WriteAsync(Stream output, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("A restore must not create a logical backup.");
    }

    private sealed class FixtureFile : IBrowserFile
    {
        public string Name => "synthetic.dump";
        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
        public long Size => 5;
        public string ContentType => "application/octet-stream";
        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default)
            => new MemoryStream("PGDMP"u8.ToArray());
    }
}
