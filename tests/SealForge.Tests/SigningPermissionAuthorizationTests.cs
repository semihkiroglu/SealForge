using Microsoft.EntityFrameworkCore;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services;

namespace SealForge.Tests;

public sealed class SigningPermissionAuthorizationTests
{
    [Fact]
    public async Task Authorization_DeniesMissingAndForeignPermissionEvenForAdmin()
    {
        await using var db = Db();
        var owner = new User("Owner", "owner@example.com");
        var admin = new User("Admin", "admin@example.com", true);
        var token = SigningTestInventory.Token();
        var cert = SigningTestInventory.Certificate(token);
        var permission = SigningTestInventory.Permission(cert, owner.Id);
        db.AddRange(owner, admin, token, cert, permission);
        await db.SaveChangesAsync();
        var auth = new SigningPermissionAuthorizationService(db);
        Assert.False((await auth.AuthorizeAsync(Guid.Empty, admin.Id, null)).IsAuthorized);
        Assert.False((await auth.AuthorizeAsync(permission.Id, admin.Id, null)).IsAuthorized);
        Assert.True((await auth.AuthorizeAsync(permission.Id, owner.Id, null)).IsAuthorized);
    }

    [Fact]
    public async Task Authorization_AllowsSeveralPrincipalsAndCertificatesOnOneToken()
    {
        await using var db = Db();
        var first = new User("One", "one@example.com");
        var second = new User("Two", "two@example.com");
        var token = SigningTestInventory.Token();
        var cert = SigningTestInventory.Certificate(token);
        var otherCert = SigningTestInventory.Certificate(token, "Other");
        var p1 = SigningTestInventory.Permission(cert, first.Id);
        var p2 = SigningTestInventory.Permission(cert, second.Id);
        var p3 = SigningTestInventory.Permission(otherCert, first.Id);
        db.AddRange(first, second, token, cert, otherCert, p1, p2, p3);
        await db.SaveChangesAsync();
        var auth = new SigningPermissionAuthorizationService(db);
        Assert.True((await auth.AuthorizeAsync(p1.Id, first.Id, null)).IsAuthorized);
        Assert.True((await auth.AuthorizeAsync(p2.Id, second.Id, null)).IsAuthorized);
        Assert.Equal(otherCert.Fingerprint, (await auth.AuthorizeAsync(p3.Id, first.Id, null)).Target!.CertificateFingerprint);
    }

    [Theory]
    [InlineData("revoke")]
    [InlineData("regrant")]
    [InlineData("principal")]
    [InlineData("token")]
    public async Task PendingJob_IsDeniedWhenAuthorizationChanges(string mutation)
    {
        await using var db = Db();
        var user = new User("Owner", "owner@example.com");
        var token = SigningTestInventory.Token();
        var cert = SigningTestInventory.Certificate(token);
        var permission = SigningTestInventory.Permission(cert, user.Id);
        var job = new SigningJob("queued", "app.exe", ArtifactType.Exe);
        job.BindPermission(permission, cert, token);
        job.Enqueue();
        db.AddRange(user, token, cert, permission, job);
        await db.SaveChangesAsync();
        switch (mutation)
        {
            case "principal": user.Disable(); break;
            case "token": token.Retire(); break;
            default:
                permission.Configure(permission.Name, user.Id, null, cert.Id, false);
                if (mutation == "regrant") permission.Configure(permission.Name, user.Id, null, cert.Id, true);
                break;
        }
        await db.SaveChangesAsync();
        Assert.False((await new SigningPermissionAuthorizationService(db).AuthorizeJobAsync(job)).IsAuthorized);
    }

    [Fact]
    public async Task Authorization_DeniesIneligibleCertificateAndExpiredApiClient()
    {
        await using var db = Db();
        var client = new ApiClient("CI", "prefix", "hash", "submit");
        var token = SigningTestInventory.Token();
        var cert = SigningTestInventory.Certificate(token, codeSigning: false);
        var permission = SigningTestInventory.Permission(cert, apiClientId: client.Id);
        db.AddRange(client, token, cert, permission);
        await db.SaveChangesAsync();
        var auth = new SigningPermissionAuthorizationService(db);
        Assert.False((await auth.AuthorizeAsync(permission.Id, null, client.Id)).IsAuthorized);
        client.SetExpiry(DateTimeOffset.UtcNow.AddMinutes(-1));
        await db.SaveChangesAsync();
        Assert.False((await auth.AuthorizeAsync(permission.Id, null, client.Id)).IsAuthorized);
    }

    private static SealForgeDbContext Db() => new(new DbContextOptionsBuilder<SealForgeDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
