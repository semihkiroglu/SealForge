using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class AdminTokenConfigurationServiceTests
{
    [Fact]
    public async Task ClearSelectionAsync_RemovesAllSelectionKeysAndAudits()
    {
        await using var db = CreateDbContext();
        SeedSelection(db);
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.ClearSelectionAsync();

        Assert.True(result.Succeeded);
        Assert.Null(await service.GetSelectionAsync());
        Assert.Empty(await db.RuntimeConfigurations
            .Where(configuration => TokenRuntimeConfigurationKeys.SelectionKeys.Contains(configuration.Key))
            .ToListAsync());
        Assert.Contains(audit.Records, record =>
            record.EventType == "TokenConfigurationRemoved" &&
            record.Outcome == AuditOutcomes.Success &&
            record.ActorUserId == admin.Id);
    }

    [Fact]
    public async Task ClearSelectionAsync_WhenNoSelectionIsPersisted_StillSucceeds()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.ClearSelectionAsync();

        Assert.True(result.Succeeded);
        Assert.Null(await service.GetSelectionAsync());
        Assert.Contains(audit.Records, record => record.EventType == "TokenConfigurationRemoved");
    }

    [Fact]
    public async Task ClearSelectionAsync_WithoutFreshMfaIsDeniedAndKeepsSelection()
    {
        await using var db = CreateDbContext();
        SeedSelection(db);
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var service = CreateService(db, StaleAdmin(admin.Id), audit);

        var result = await service.ClearSelectionAsync();

        Assert.False(result.Succeeded);
        Assert.NotNull(await service.GetSelectionAsync());
        Assert.NotEmpty(await db.RuntimeConfigurations
            .Where(configuration => TokenRuntimeConfigurationKeys.SelectionKeys.Contains(configuration.Key))
            .ToListAsync());
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task ClearSelectionAsync_NonAdminIsDeniedAndKeepsSelection()
    {
        await using var db = CreateDbContext();
        SeedSelection(db);
        var nonAdmin = new User("User", "user@example.com");
        db.Users.Add(nonAdmin);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var service = CreateService(db, new AdminActionAuthorization
        {
            IsAdmin = false,
            IsMfaAuthenticated = true,
            IsMfaFresh = true,
            AdminUserId = nonAdmin.Id.ToString()
        }, audit);

        var result = await service.ClearSelectionAsync();

        Assert.False(result.Succeeded);
        Assert.NotNull(await service.GetSelectionAsync());
        Assert.Empty(audit.Records);
    }

    private static SealForgeDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase($"AdminTokenConfiguration-{Guid.NewGuid()}")
            .Options;
        return new SealForgeDbContext(options);
    }

    private static void SeedSelection(SealForgeDbContext db)
    {
        db.RuntimeConfigurations.AddRange(
            new RuntimeConfiguration(TokenRuntimeConfigurationKeys.SelectedSlot, "0", "Selected PKCS#11 token slot.", isRuntimeModifiable: true),
            new RuntimeConfiguration(TokenRuntimeConfigurationKeys.SelectedLabel, "SealForge Test Cert", "Selected PKCS#11 certificate label.", isRuntimeModifiable: true),
            new RuntimeConfiguration(TokenRuntimeConfigurationKeys.SelectedThumbprint, "85AADC6657F7BE59F4462174EF50AAB4A4AE3F54", "Selected PKCS#11 certificate SHA-1 thumbprint.", isRuntimeModifiable: true),
            new RuntimeConfiguration(TokenRuntimeConfigurationKeys.SourceLib, "/usr/lib/softhsm/libsofthsm2.so", "Selected PKCS#11 source library path.", isRuntimeModifiable: true));
    }

    private static AdminTokenConfigurationService CreateService(
        SealForgeDbContext db,
        AdminActionAuthorization authorization,
        IAuditService auditService) =>
        new(db, new StubAdminActionAuthorizationService(authorization),
            new StubSessionAuthorizationGuard(), auditService);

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
