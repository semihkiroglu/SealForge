using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class AdminUserManagementServiceTests
{
    [Fact]
    public async Task SetEnabledAsync_DisablesUserAndPersistsSessionInvalidation()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        var target = new User("Target", "target@example.com");
        db.Users.AddRange(admin, target);
        await db.SaveChangesAsync();
        var originalStamp = target.SecurityStamp;
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.SetEnabledAsync(target.Id, enabled: false);

        Assert.True(result.Succeeded);
        Assert.True(result.Changed);
        Assert.False(target.Enabled);
        Assert.NotEqual(originalStamp, target.SecurityStamp);
        Assert.Contains(audit.Records, r =>
            r.EventType == AuditEventTypes.UserDisabled &&
            r.Outcome == AuditOutcomes.Success &&
            r.ActorUserId == admin.Id);
    }

    [Fact]
    public async Task SetAdminRoleAsync_PromotesUserAndPersistsSessionInvalidation()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        var target = new User("Target", "target@example.com");
        db.Users.AddRange(admin, target);
        await db.SaveChangesAsync();
        var originalStamp = target.SecurityStamp;
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.SetAdminRoleAsync(target.Id, isAdmin: true);

        Assert.True(result.Succeeded);
        Assert.True(result.Changed);
        Assert.True(target.IsAdmin);
        Assert.NotEqual(originalStamp, target.SecurityStamp);
        Assert.Contains(audit.Records, r =>
            r.EventType == AuditEventTypes.UserAdminRoleGranted &&
            r.Outcome == AuditOutcomes.Success &&
            r.ActorUserId == admin.Id);
    }

    [Fact]
    public async Task SetEnabledAsync_StaleMfaIsDeniedWithoutMutation()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        var target = new User("Target", "target@example.com");
        db.Users.AddRange(admin, target);
        await db.SaveChangesAsync();
        var originalStamp = target.SecurityStamp;
        var audit = new StubAuditService();
        var service = CreateService(db, StaleAdmin(admin.Id), audit);

        var result = await service.SetEnabledAsync(target.Id, enabled: false);

        Assert.False(result.Succeeded);
        Assert.False(result.Changed);
        Assert.True(target.Enabled);
        Assert.Equal(originalStamp, target.SecurityStamp);
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task SetAdminRoleAsync_LastEnabledAdminCannotBeDemoted()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        var originalStamp = admin.SecurityStamp;
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.SetAdminRoleAsync(admin.Id, isAdmin: false);

        Assert.False(result.Succeeded);
        Assert.False(result.Changed);
        Assert.True(admin.IsAdmin);
        Assert.Equal(originalStamp, admin.SecurityStamp);
        Assert.Contains("last enabled administrator", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task SetEnabledAsync_ClaimedAdminWhoIsNotCurrentAdminIsDenied()
    {
        await using var db = CreateDbContext();
        var claimedAdmin = new User("Former Admin", "former@example.com");
        var target = new User("Target", "target@example.com");
        db.Users.AddRange(claimedAdmin, target);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(claimedAdmin.Id), audit);

        var result = await service.SetEnabledAsync(target.Id, enabled: false);

        Assert.False(result.Succeeded);
        Assert.True(target.Enabled);
        Assert.Empty(audit.Records);
    }

    private static SealForgeDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase($"AdminUserManagement-{Guid.NewGuid()}")
            .Options;
        return new SealForgeDbContext(options);
    }

    private static AdminUserManagementService CreateService(
        SealForgeDbContext db,
        AdminActionAuthorization authorization,
        IAuditService auditService) =>
        new(db, new StubAdminActionAuthorizationService(authorization), auditService);

    private static AdminActionAuthorization FreshAdmin(Guid adminId) => new()
    {
        IsAdmin = true,
        IsMfaAuthenticated = true,
        IsMfaFresh = true,
        AdminUserId = adminId.ToString()
    };

    private static AdminActionAuthorization StaleAdmin(Guid adminId) => new()
    {
        IsAdmin = true,
        IsMfaAuthenticated = true,
        IsMfaFresh = false,
        AdminUserId = adminId.ToString()
    };
}

internal sealed class StubAdminActionAuthorizationService(AdminActionAuthorization result)
    : IAdminActionAuthorizationService
{
    public Task<AdminActionAuthorization> GetCurrentAsync() => Task.FromResult(result);
}

internal sealed class StubAuditService : IAuditService
{
    private readonly List<AuditRecord> _records = new();
    public IReadOnlyList<AuditRecord> Records => _records.AsReadOnly();

    public Task RecordAuditAsync(AuditRecord record, CancellationToken cancellationToken = default)
    {
        _records.Add(record);
        return Task.CompletedTask;
    }

    public Task RecordAccessAsync(AccessRecord record, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
