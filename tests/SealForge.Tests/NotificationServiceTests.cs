using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class NotificationServiceTests
{
    [Fact]
    public async Task RefreshAsync_IncludesOnlyActiveCriticalHealthWarnings()
    {
        var userId = Guid.NewGuid();
        var health = new StubHealthWarningService
        {
            Warnings =
            [
                new HealthWarning
                {
                    Code = "CRITICAL_ACTIVE",
                    Message = "Critical message",
                    Severity = HealthWarningSeverity.Critical
                },
                new HealthWarning
                {
                    Code = "WARNING_ONLY",
                    Message = "Warning message",
                    Severity = HealthWarningSeverity.Warning
                },
                new HealthWarning
                {
                    Code = "INFO_ONLY",
                    Message = "Info message",
                    Severity = HealthWarningSeverity.Info
                }
            ]
        };
        using var fixture = CreateFixture(userId, health, isAdmin: true);

        await fixture.Service.RefreshAsync();

        var notification = Assert.Single(fixture.Service.Notifications);
        Assert.Equal(NotificationSource.Health, notification.Source);
        Assert.Equal(NotificationKind.Critical, notification.Kind);
        Assert.Equal("Critical message", notification.Message);
        Assert.Equal("/admin/health", notification.TargetUrl);
    }

    [Fact]
    public async Task RefreshAsync_RemovesResolvedHealthWarnings_AndMarkAllAsReadUpdatesUnreadCount()
    {
        var health = new StubHealthWarningService
        {
            Warnings =
            [
                new HealthWarning
                {
                    Code = "CRITICAL_ACTIVE",
                    Message = "Critical message",
                    Severity = HealthWarningSeverity.Critical
                }
            ]
        };
        using var fixture = CreateFixture(Guid.NewGuid(), health, isAdmin: true);

        await fixture.Service.RefreshAsync();
        Assert.Equal(1, fixture.Service.UnreadCount);

        await fixture.Service.MarkAllAsReadAsync();
        Assert.Equal(0, fixture.Service.UnreadCount);

        health.Warnings = [];
        await fixture.Service.RefreshAsync();

        Assert.Empty(fixture.Service.Notifications);
        Assert.Equal(0, fixture.Service.UnreadCount);
    }

    [Fact]
    public async Task MarkAllAsRead_PersistsHealthAcknowledgement_AcrossCircuitReload()
    {
        var health = new StubHealthWarningService
        {
            Warnings =
            [
                new HealthWarning
                {
                    Code = "CRITICAL_ACTIVE",
                    Message = "Critical message",
                    Severity = HealthWarningSeverity.Critical
                }
            ]
        };
        using var fixture = CreateFixture(Guid.NewGuid(), health, isAdmin: true);
        await fixture.Service.RefreshAsync();
        Assert.Equal(1, fixture.Service.UnreadCount);

        await fixture.Service.MarkAllAsReadAsync();

        // A page reload creates a new circuit-scoped service on the same DB.
        var reloaded = fixture.CreateService();
        await reloaded.RefreshAsync();

        Assert.Empty(reloaded.Notifications);
        Assert.Equal(0, reloaded.UnreadCount);
        Assert.Single(fixture.Database.NotificationAcknowledgements);
    }

    [Fact]
    public async Task HealthAcknowledgement_IsRemovedWhenWarningResolves_AndRecurrenceNotifiesAgain()
    {
        var health = new StubHealthWarningService
        {
            Warnings =
            [
                new HealthWarning
                {
                    Code = "CRITICAL_ACTIVE",
                    Message = "Critical message",
                    Severity = HealthWarningSeverity.Critical
                }
            ]
        };
        using var fixture = CreateFixture(Guid.NewGuid(), health, isAdmin: true);
        await fixture.Service.RefreshAsync();
        await fixture.Service.MarkAllAsReadAsync();

        health.Warnings = [];
        var resolved = fixture.CreateService();
        await resolved.RefreshAsync();
        Assert.Empty(fixture.Database.NotificationAcknowledgements);

        health.Warnings =
        [
            new HealthWarning
            {
                Code = "CRITICAL_ACTIVE",
                Message = "Critical message",
                Severity = HealthWarningSeverity.Critical
            }
        ];
        var recurring = fixture.CreateService();
        await recurring.RefreshAsync();

        var notification = Assert.Single(recurring.Notifications);
        Assert.Equal("CRITICAL_ACTIVE", notification.Key);
    }

    [Fact]
    public async Task RefreshAsync_HidesAdminOnlyHealthWarningsFromNonAdminUsers()
    {
        var health = new StubHealthWarningService
        {
            Warnings =
            [
                new HealthWarning
                {
                    Code = "CRITICAL_ACTIVE",
                    Message = "Critical message",
                    Severity = HealthWarningSeverity.Critical
                }
            ]
        };
        using var fixture = CreateFixture(Guid.NewGuid(), health);

        await fixture.Service.RefreshAsync();

        Assert.Empty(fixture.Service.Notifications);
    }

    [Fact]
    public async Task RefreshAsync_CreatesSigningNotificationsForAllTerminalStatuses_AndExcludesOtherUsers()
    {
        var userId = Guid.NewGuid();
        using var fixture = CreateFixture(userId, new StubHealthWarningService());
        var jobs = new[]
        {
            CreateReadyJob(userId, "ready.exe"),
            CreateFailedJob(userId, "failed.dll"),
            CreateCancelledJob(userId, "cancelled.msi"),
            CreateBlockedJob(userId, "blocked.nupkg"),
            CreateExpiredJob(userId, "expired.exe"),
            CreateFailedJob(Guid.NewGuid(), "other-user.exe")
        };
        fixture.Database.SigningJobs.AddRange(jobs);
        await fixture.Database.SaveChangesAsync();

        await fixture.Service.RefreshAsync();

        var notifications = fixture.Service.Notifications
            .Where(notification => notification.Source == NotificationSource.Signing)
            .ToList();
        Assert.Equal(5, notifications.Count);
        Assert.Contains(notifications, notification => notification.Message == "Signing completed: ready.exe");
        Assert.Contains(notifications, notification => notification.Message == "Signing failed: failed.dll");
        Assert.Contains(notifications, notification => notification.Message == "Signing cancelled: cancelled.msi");
        Assert.Contains(notifications, notification => notification.Message == "Blocked by token state: blocked.nupkg");
        Assert.Contains(notifications, notification => notification.Message == "Signing expired: expired.exe");
        Assert.DoesNotContain(notifications, notification => notification.Message.Contains("other-user.exe", StringComparison.Ordinal));
        Assert.All(notifications, notification => Assert.Equal("/jobs", notification.TargetUrl));
    }

    [Fact]
    public async Task RefreshAsync_DeduplicatesUnchangedSigningStatus_AndAddsNotificationWhenStatusChanges()
    {
        var userId = Guid.NewGuid();
        using var fixture = CreateFixture(userId, new StubHealthWarningService());
        var job = CreateReadyJob(userId, "sample.exe");
        fixture.Database.SigningJobs.Add(job);
        await fixture.Database.SaveChangesAsync();

        await fixture.Service.RefreshAsync();
        await fixture.Service.RefreshAsync();
        Assert.Single(fixture.Service.Notifications);

        job = fixture.Database.SigningJobs.Single();
        job.Expire();
        await fixture.Database.SaveChangesAsync();
        await fixture.Service.RefreshAsync();

        var signingNotifications = fixture.Service.Notifications
            .Where(notification => notification.Source == NotificationSource.Signing)
            .ToList();
        Assert.Equal(2, signingNotifications.Count);
        Assert.Contains(signingNotifications, notification => notification.Message == "Signing completed: sample.exe");
        Assert.Contains(signingNotifications, notification => notification.Message == "Signing expired: sample.exe");
    }

    [Fact]
    public async Task RefreshAsync_RetainsOnlyTheNewestTwentyNotifications()
    {
        var userId = Guid.NewGuid();
        using var fixture = CreateFixture(userId, new StubHealthWarningService());
        for (var index = 0; index < 25; index++)
            fixture.Database.SigningJobs.Add(CreateFailedJob(userId, $"sample-{index}.exe"));
        await fixture.Database.SaveChangesAsync();

        await fixture.Service.RefreshAsync();

        Assert.Equal(NotificationService.MaxNotificationCount, fixture.Service.Notifications.Count);
    }

    private static SigningJob CreateReadyJob(Guid userId, string fileName)
    {
        var job = CreateQueuedJob(userId, fileName);
        job.StartProcessing();
        job.RecordSignSuccess();
        job.RecordTimestampSuccess();
        job.RecordVerifySuccess();
        job.MarkReadyForDownload($"output/{fileName}");
        return job;
    }

    private static SigningJob CreateExpiredJob(Guid userId, string fileName)
    {
        var job = CreateReadyJob(userId, fileName);
        job.Expire();
        return job;
    }

    private static SigningJob CreateFailedJob(Guid userId, string fileName)
    {
        var job = CreateQueuedJob(userId, fileName);
        job.StartProcessing();
        job.RecordSignFailure("test failure");
        return job;
    }

    private static SigningJob CreateCancelledJob(Guid userId, string fileName)
    {
        var job = CreateQueuedJob(userId, fileName);
        job.Cancel();
        return job;
    }

    private static SigningJob CreateBlockedJob(Guid userId, string fileName)
    {
        var job = CreateQueuedJob(userId, fileName);
        job.BlockByTokenState();
        return job;
    }

    private static SigningJob CreateQueuedJob(Guid userId, string fileName)
    {
        var job = new SigningJob(Guid.NewGuid().ToString("N"), fileName, ArtifactType.Exe);
        job.AssignToUser(userId);
        job.Enqueue();
        return job;
    }

    private static NotificationFixture CreateFixture(
        Guid userId,
        StubHealthWarningService health,
        bool isAdmin = false)
    {
        var databaseName = $"NotificationService-{Guid.NewGuid()}";
        var services = new ServiceCollection();
        services.AddSingleton<IHealthWarningService>(health);
        services.AddDbContext<SealForgeDbContext>(options => options.UseInMemoryDatabase(databaseName));
        var provider = services.BuildServiceProvider();
        var database = new SealForgeDbContext(
            new DbContextOptionsBuilder<SealForgeDbContext>()
                .UseInMemoryDatabase(databaseName)
                .Options);
        var authentication = new FixedAuthenticationStateProvider(userId, isAdmin);
        var service = new NotificationService(authentication, provider.GetRequiredService<IServiceScopeFactory>());
        return new NotificationFixture(provider, database, service, authentication);
    }

    private sealed class NotificationFixture : IDisposable
    {
        private readonly FixedAuthenticationStateProvider _authentication;

        public NotificationFixture(
            ServiceProvider provider,
            SealForgeDbContext database,
            NotificationService service,
            FixedAuthenticationStateProvider authentication)
        {
            Provider = provider;
            Database = database;
            Service = service;
            _authentication = authentication;
        }

        public ServiceProvider Provider { get; }
        public SealForgeDbContext Database { get; }
        public NotificationService Service { get; }

        public NotificationService CreateService() => new(
            _authentication,
            Provider.GetRequiredService<IServiceScopeFactory>());

        public void Dispose()
        {
            Database.Dispose();
            Provider.Dispose();
        }
    }

    private sealed class FixedAuthenticationStateProvider : AuthenticationStateProvider
    {
        private readonly AuthenticationState _state;

        public FixedAuthenticationStateProvider(Guid userId, bool isAdmin)
        {
            List<Claim> claims = [new Claim(ClaimTypes.NameIdentifier, userId.ToString())];
            if (isAdmin)
                claims.Add(new Claim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue));

            var identity = new ClaimsIdentity(claims, "Test");
            _state = new AuthenticationState(new ClaimsPrincipal(identity));
        }

        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(_state);
    }

    private sealed class StubHealthWarningService : IHealthWarningService
    {
        public List<HealthWarning> Warnings { get; set; } = [];

        public Task<List<HealthWarning>> GetWarningsAsync() =>
            Task.FromResult(Warnings);
    }
}
