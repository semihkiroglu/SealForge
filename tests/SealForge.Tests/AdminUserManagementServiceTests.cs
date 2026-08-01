using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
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
    public async Task CreateUserAsync_LocalRealmHashesPasswordAndLeavesMfaUnenrolled()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        var localRealm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(localRealm);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.CreateUserAsync(
            "  New User  ",
            " NEW@example.com ",
            "Initial-password-123",
            isAdmin: true,
            realmName: null);

        Assert.True(result.Succeeded);
        Assert.True(result.Changed);
        Assert.NotNull(result.User);
        Assert.Equal("New User", result.User!.DisplayName);
        Assert.Equal("NEW@example.com", result.User.Email);
        Assert.True(result.User.IsAdmin);
        Assert.False(result.User.MfaEnrolled);
        var mfaState = await db.MfaStates.SingleAsync(state => state.UserId == result.User.Id);
        Assert.False(mfaState.Enrolled);
        Assert.False(mfaState.ResetRequired);

        var identity = await db.UserIdentities.SingleAsync(identity => identity.UserId == result.User.Id);
        Assert.Equal(localRealm.Id, identity.AuthRealmId);
        Assert.Equal("NEW@example.com", identity.Username);
        Assert.NotNull(identity.PasswordHash);
        Assert.NotEqual("Initial-password-123", identity.PasswordHash);
        Assert.Equal(
            PasswordVerificationResult.Success,
            new PasswordHasher<User>().VerifyHashedPassword(
                result.User,
                identity.PasswordHash,
                "Initial-password-123"));
        Assert.Contains(audit.Records, record =>
            record.EventType == AuditEventTypes.UserCreated &&
            record.Outcome == AuditOutcomes.Success &&
            record.ActorUserId == admin.Id);
    }

    [Fact]
    public async Task CreateUserAsync_WithoutPasswordCreatesResettableLocalIdentity()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true));
        await db.SaveChangesAsync();
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService());

        var result = await service.CreateUserAsync(
            "Reset User",
            "reset@example.com",
            initialPassword: null,
            isAdmin: false,
            realmName: AuthRealm.LocalRealmName);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.User);
        var identity = await db.UserIdentities.SingleAsync(identity => identity.UserId == result.User!.Id);
        Assert.NotNull(identity.PasswordHash);
        Assert.Equal(
            PasswordVerificationResult.Failed,
            new PasswordHasher<User>().VerifyHashedPassword(
                result.User,
                identity.PasswordHash,
                "not-the-generated-password"));
        var mfaState = await db.MfaStates.SingleAsync(state => state.UserId == result.User.Id);
        Assert.False(mfaState.Enrolled);
    }

    [Fact]
    public async Task CreateUserAsync_NonLocalRealmIsRejected()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        var localRealm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(localRealm);
        await db.SaveChangesAsync();
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService());

        var result = await service.CreateUserAsync(
            "Directory User",
            "ldap@example.com",
            initialPassword: "this-password-is-valid",
            isAdmin: false,
            realmName: "CORP");

        Assert.False(result.Succeeded);
        Assert.Contains("Only local user creation", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Empty(await db.UserIdentities.ToListAsync());
        Assert.Empty(await db.MfaStates.ToListAsync());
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
        new(db, new StubAdminActionAuthorizationService(authorization),
            new StubSessionAuthorizationGuard(), auditService,
            new StubSessionActivityStore());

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

internal sealed class StubSessionActivityStore : ISessionActivityStore
{
    public void Register(string sid, Guid userId, DateTimeOffset createdAtUtc) { }
    public SessionValidationOutcome TryValidateAndTouch(string sid, DateTimeOffset now, TimeSpan absoluteLimit, TimeSpan idleLimit, bool securityStampValid)
        => SessionValidationOutcome.EntryNotFound;
    public SessionValidationOutcome TryValidate(string sid, DateTimeOffset now, TimeSpan absoluteLimit, TimeSpan idleLimit, bool securityStampValid)
        => SessionValidationOutcome.EntryNotFound;
    public bool RecordActivity(string sid, DateTimeOffset now, TimeSpan coalesceWindow) => false;
    public void Revoke(string sid, string reason) { }
    public SessionDeadlines? GetDeadlines(string sid, DateTimeOffset now, TimeSpan absoluteLimit, TimeSpan idleLimit) => null;
    public bool TryContinue(string sid, DateTimeOffset now, TimeSpan absoluteLimit, TimeSpan idleLimit, bool securityStampValid) => false;
    public DateTimeOffset GetEffectiveDeadline(string sid, DateTimeOffset now, TimeSpan absoluteLimit, TimeSpan idleLimit) => now;
    public bool MarkAudited(string sid) => true;
    public SessionActivityEntry? GetEntry(string sid) => null;
    public int RevokeAllForUser(Guid userId, string reason) => 0;
}

internal sealed class StubSessionAuthorizationGuard : ISessionAuthorizationGuard
{
    public Task<SessionGuardResult> AuthorizeAsync(
        string category,
        bool requireAdmin = true,
        bool requireMfaFresh = true,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new SessionGuardResult(true, null));

    public Task<SessionGuardResult> AuthorizeAsync(
        ClaimsPrincipal principal,
        string category,
        bool requireAdmin = true,
        bool requireMfaFresh = true,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new SessionGuardResult(true, null));
}
