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
        var admin = new User("Admin", isAdmin: true);
        var target = new User("Target");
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
        var admin = new User("Admin", isAdmin: true);
        var target = new User("Target");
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
        var admin = new User("Admin", isAdmin: true);
        var localRealm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(localRealm);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.CreateUserAsync(
            "  New User  ",
            "  newuser  ",
            "Initial-password-123",
            isAdmin: true,
            realmName: null);

        Assert.True(result.Succeeded);
        Assert.True(result.Changed);
        Assert.NotNull(result.User);
        Assert.Equal("New User", result.User!.DisplayName);
        Assert.True(result.User.IsAdmin);
        Assert.False(result.User.MfaEnrolled);
        var mfaState = await db.MfaStates.SingleAsync(state => state.UserId == result.User.Id);
        Assert.False(mfaState.Enrolled);
        Assert.False(mfaState.ResetRequired);

        var identity = await db.UserIdentities.SingleAsync(identity => identity.UserId == result.User.Id);
        Assert.Equal(localRealm.Id, identity.AuthRealmId);
        Assert.Equal("newuser", identity.Username);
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
    public async Task CreateUserAsync_WithoutPasswordReturnsGeneratedPasswordThatVerifies()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", isAdmin: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true));
        await db.SaveChangesAsync();
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService());

        var result = await service.CreateUserAsync(
            "Reset User",
            "reset.user",
            initialPassword: null,
            isAdmin: false,
            realmName: AuthRealm.LocalRealmName);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.User);
        var generatedPassword = Assert.IsType<string>(result.InitialPassword);
        Assert.Null(PasswordPolicy.ValidateNewPassword(generatedPassword));
        var identity = await db.UserIdentities.SingleAsync(identity => identity.UserId == result.User!.Id);
        Assert.NotNull(identity.PasswordHash);
        Assert.Equal(
            PasswordVerificationResult.Success,
            new PasswordHasher<User>().VerifyHashedPassword(
                result.User,
                identity.PasswordHash,
                generatedPassword));
        var mfaState = await db.MfaStates.SingleAsync(state => state.UserId == result.User.Id);
        Assert.False(mfaState.Enrolled);
    }

    [Fact]
    public async Task CreateUserAsync_UnknownRealmIsRejected()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", isAdmin: true);
        var localRealm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(localRealm);
        await db.SaveChangesAsync();
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService());

        var result = await service.CreateUserAsync(
            "Directory User",
            "directory.user",
            initialPassword: null,
            isAdmin: false,
            realmName: "CORP");

        Assert.False(result.Succeeded);
        Assert.Contains("not available", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Empty(await db.UserIdentities.ToListAsync());
        Assert.Empty(await db.MfaStates.ToListAsync());
    }

    [Fact]
    public async Task CreateUserAsync_LdapRealmRejectsInitialPassword()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", isAdmin: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(CreateLdapRealm());
        await db.SaveChangesAsync();
        var resolver = new StubLdapDirectoryService();
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService(), resolver);

        var result = await service.CreateUserAsync(
            "Directory User",
            "directory.user",
            initialPassword: "Initial-password-123",
            isAdmin: false,
            realmName: "CORP");

        Assert.False(result.Succeeded);
        Assert.Contains("do not have a local password", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, resolver.ResolveCalls);
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Empty(await db.UserIdentities.ToListAsync());
    }

    [Fact]
    public async Task CreateUserAsync_LdapRealmReturnsResolverFailureReason()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", isAdmin: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(CreateLdapRealm());
        await db.SaveChangesAsync();
        var resolver = new StubLdapDirectoryService
        {
            ResolveResult = new LdapDirectoryResult(false, "No matching directory entry was found.", null)
        };
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService(), resolver);

        var result = await service.CreateUserAsync(
            "Directory User",
            "directory.user",
            initialPassword: null,
            isAdmin: false,
            realmName: "CORP");

        Assert.False(result.Succeeded);
        Assert.Equal("No matching directory entry was found.", result.Error);
        Assert.Equal(1, resolver.ResolveCalls);
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Empty(await db.UserIdentities.ToListAsync());
    }

    [Fact]
    public async Task CreateUserAsync_LdapRealmCreatesIdentityWithResolvedDistinguishedName()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", isAdmin: true);
        var ldapRealm = CreateLdapRealm();
        db.Users.Add(admin);
        db.AuthRealms.Add(ldapRealm);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var resolver = new StubLdapDirectoryService
        {
            ResolveResult = new LdapDirectoryResult(
                true, null, "CN=Directory User,OU=People,DC=corp,DC=test")
        };
        var service = CreateService(db, FreshAdmin(admin.Id), audit, resolver);

        var result = await service.CreateUserAsync(
            "Directory User",
            "directory.user",
            initialPassword: null,
            isAdmin: false,
            realmName: "CORP");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.User);
        var identity = await db.UserIdentities.SingleAsync(
            candidate => candidate.UserId == result.User!.Id);
        Assert.Equal(ldapRealm.Id, identity.AuthRealmId);
        Assert.Equal("CN=Directory User,OU=People,DC=corp,DC=test", identity.DistinguishedName);
        Assert.Null(identity.PasswordHash);
        var mfaState = await db.MfaStates.SingleAsync(state => state.UserId == result.User.Id);
        Assert.False(mfaState.Enrolled);
        Assert.Contains(audit.Records, record =>
            record.EventType == AuditEventTypes.UserCreated &&
            record.Metadata is not null &&
            Equals(record.Metadata["AuthRealm"], "CORP"));
    }

    [Fact]
    public async Task CreateUserAsync_WithoutUsernameIsRejected()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", isAdmin: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true));
        await db.SaveChangesAsync();
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService());

        var result = await service.CreateUserAsync(
            "No Username",
            "   ",
            initialPassword: null,
            isAdmin: false,
            realmName: null);

        Assert.False(result.Succeeded);
        Assert.Contains("Username is required", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Empty(await db.UserIdentities.ToListAsync());
    }

    [Fact]
    public async Task CreateUserAsync_DuplicateUsernameInLocalRealmIsRejected()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", isAdmin: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true));
        await db.SaveChangesAsync();
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService());

        var first = await service.CreateUserAsync(
            "First User", "duplicate.user", initialPassword: null, isAdmin: false, realmName: null);
        var second = await service.CreateUserAsync(
            "Second User", "DUPLICATE.USER", initialPassword: null, isAdmin: false, realmName: null);

        Assert.True(first.Succeeded);
        Assert.False(second.Succeeded);
        Assert.Contains("already exists", second.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, await db.Users.CountAsync());
        Assert.Equal(1, await db.UserIdentities.CountAsync());
    }

    [Fact]
    public async Task CreateUserAsync_CreatedUserCanBeLookedUpByUsername()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", isAdmin: true);
        var localRealm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
        db.Users.Add(admin);
        db.AuthRealms.Add(localRealm);
        await db.SaveChangesAsync();
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService());

        var result = await service.CreateUserAsync(
            "Lookup User", "lookup.user", initialPassword: null, isAdmin: false, realmName: null);

        Assert.True(result.Succeeded);
        var found = await db.Users.SingleAsync(user =>
            db.UserIdentities.Any(identity =>
                identity.UserId == user.Id &&
                identity.AuthRealmId == localRealm.Id &&
                identity.Username == "lookup.user"));
        Assert.Equal(result.User!.Id, found.Id);
    }

    [Fact]
    public async Task SetEnabledAsync_StaleMfaIsDeniedWithoutMutation()
    {
        await using var db = CreateDbContext();
        var admin = new User("Admin", isAdmin: true);
        var target = new User("Target");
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
        var admin = new User("Admin", isAdmin: true);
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
        var claimedAdmin = new User("Former Admin");
        var target = new User("Target");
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

    private static AuthRealm CreateLdapRealm()
    {
        var realm = new AuthRealm("CORP", "Corporate Directory", isBuiltIn: false);
        realm.ConfigureLdap(
            "ldap.corp.test",
            636,
            "DC=corp,DC=test",
            "CN=svc-sealforge,DC=corp,DC=test",
            "service-secret",
            null);
        return realm;
    }

    private static AdminUserManagementService CreateService(
        SealForgeDbContext db,
        AdminActionAuthorization authorization,
        IAuditService auditService,
        ILdapDirectoryService? ldapDirectoryService = null) =>
        new(db, new StubAdminActionAuthorizationService(authorization),
            new StubSessionAuthorizationGuard(), auditService,
            new StubSessionActivityStore(), ldapDirectoryService);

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

internal sealed class StubLdapDirectoryService : ILdapDirectoryService
{
    public int ResolveCalls { get; private set; }

    public LdapDirectoryResult ResolveResult { get; set; } =
        new(false, "The LDAP directory account could not be resolved.", null);

    public Task<LdapConnectionTestResult> TestConnectionAsync(
        AuthRealm realm,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new LdapConnectionTestResult(false, "Not used by this test."));

    public Task<LdapDirectoryResult> ResolveDistinguishedNameAsync(
        AuthRealm realm,
        string username,
        CancellationToken cancellationToken = default)
    {
        ResolveCalls++;
        return Task.FromResult(ResolveResult);
    }
}
