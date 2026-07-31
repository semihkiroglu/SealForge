using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;

namespace SealForge.Tests;

public sealed class InteractiveLoginTwoStepTests
{
    [Fact]
    public async Task ValidateCredentialsAsync_ValidPassword_SucceedsWithoutMfaOrPrincipal()
    {
        await using var db = CreateSeededDbContext();
        var auditService = new RecordingAuditService();
        var service = CreateService(db, auditService);

        var result = await service.ValidateCredentialsAsync(
            db.AuthRealms.Single().Id,
            "admin",
            "admin-password");

        Assert.True(result.Success);
        Assert.Null(result.FailureReason);
        Assert.False(result.RequiresMfaEnrollment);
        Assert.Empty(auditService.AuditRecords);
    }

    [Fact]
    public async Task LoginWithPasswordAsync_UnenrolledMfa_ReturnsLimitedEnrollmentSession()
    {
        await using var db = CreateSeededDbContext();
        var user = db.Users.Single();
        db.MfaStates.Add(new MfaState(user.Id));
        await db.SaveChangesAsync();
        var service = CreateService(db, new RecordingAuditService());

        var validation = await service.ValidateCredentialsAsync(
            db.AuthRealms.Single().Id,
            "admin",
            "admin-password");
        var login = await service.LoginWithPasswordAsync(
            db.AuthRealms.Single().Id,
            "admin",
            "admin-password");

        Assert.True(validation.Success);
        Assert.True(validation.RequiresMfaEnrollment);
        Assert.True(login.Success);
        Assert.NotNull(login.Principal);
        Assert.Contains(login.Principal!.Claims, claim =>
            claim.Type == AuthConstants.AuthMethodClaim &&
            claim.Value == AuthConstants.AuthMethodInteractive);
        Assert.Contains(login.Principal.Claims, claim =>
            claim.Type == ClaimTypes.Role && claim.Value == "InteractiveUser");
        Assert.DoesNotContain(login.Principal.Claims, claim =>
            claim.Type == AuthConstants.MfaAuthenticatedClaim);
        Assert.DoesNotContain(login.Principal.Claims, claim =>
            claim.Type == AuthConstants.AdminRoleClaim);
    }

    [Fact]
    public async Task ValidateCredentialsAsync_WrongPassword_FailsAndAuditsFailure()
    {
        await using var db = CreateSeededDbContext();
        var auditService = new RecordingAuditService();
        var service = CreateService(db, auditService);

        var result = await service.ValidateCredentialsAsync(
            db.AuthRealms.Single().Id,
            "admin",
            "wrong-password");

        Assert.False(result.Success);
        Assert.Contains("Invalid username or password", result.FailureReason);
        Assert.Contains(auditService.AuditRecords, record =>
            record.EventType == AuditEventTypes.InteractiveLoginFailure &&
            record.Outcome == AuditOutcomes.Failure);
    }

    [Fact]
    public async Task ValidateCredentialsAsync_DoesNotChangeExistingFullLoginFlow()
    {
        await using var db = CreateSeededDbContextWithMfa();
        var service = CreateService(db, new RecordingAuditService());

        var validation = await service.ValidateCredentialsAsync(
            db.AuthRealms.Single().Id,
            "admin",
            "admin-password");
        var login = await service.LoginWithPasswordAsync(
            db.AuthRealms.Single().Id,
            "admin",
            "admin-password",
            ComputeTotpCode());

        Assert.True(validation.Success);
        Assert.True(login.Success);
        Assert.NotNull(login.Principal);
    }

    private static InteractiveLoginService CreateService(
        SealForgeDbContext db,
        IAuditService auditService)
        => new(
            db,
            new TestInteractiveMfaPolicy(),
            new TestSecretProtector(),
            NullLogger<InteractiveLoginService>.Instance,
            auditService);

    private static SealForgeDbContext CreateSeededDbContext()
    {
        var db = new SealForgeDbContext(new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        var realm = new AuthRealm("local", "Local Realm", isBuiltIn: true);
        db.AuthRealms.Add(realm);
        db.SaveChanges();

        var user = new User("Admin User", "admin@example.com", isAdmin: true);
        db.Users.Add(user);
        db.SaveChanges();

        var passwordHash = new PasswordHasher<User>().HashPassword(user, "admin-password");
        var identity = new UserIdentity("admin", realm, passwordHash: passwordHash);
        user.AddIdentity(identity);
        db.UserIdentities.Add(identity);
        db.SaveChanges();

        return db;
    }

    private static SealForgeDbContext CreateSeededDbContextWithMfa()
    {
        var db = CreateSeededDbContext();
        var user = db.Users.Single();
        var mfaState = new MfaState(user.Id);
        var protector = new TestSecretProtector();
        mfaState.SetProtectedTotpData(protector.Protect("JBSWY3DPEHPK3PXP"));
        mfaState.MarkEnrolled();
        db.MfaStates.Add(mfaState);
        db.SaveChanges();
        return db;
    }

    private static string ComputeTotpCode()
    {
        var secretBytes = OtpNet.Base32Encoding.ToBytes("JBSWY3DPEHPK3PXP");
        var totp = new OtpNet.Totp(secretBytes, step: 30, mode: OtpNet.OtpHashMode.Sha1, totpSize: 6);
        return totp.ComputeTotp();
    }
}
