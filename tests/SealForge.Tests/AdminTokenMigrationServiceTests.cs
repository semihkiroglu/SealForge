using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class AdminTokenMigrationServiceTests
{
    [Fact]
    public async Task PreviewCurrentToken_ReportsKnownFoundAndAssignmentDiffWithoutWriting()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var token = SigningTestInventory.Token();
        var release = SigningTestInventory.Certificate(token, "Release");
        var backup = SigningTestInventory.Certificate(token, "Backup");
        token.Certificates.Add(release);
        token.Certificates.Add(backup);
        var user = new User("Alice");
        var releaseAssignment = Assignment("Alice Release", user.Id, release, enabled: true);
        var backupAssignment = Assignment("Alice Backup", user.Id, backup, enabled: false);
        db.AddRange(token, user, releaseAssignment, backupAssignment);
        await db.SaveChangesAsync();

        var renewed = SigningTestInventory.Certificate(
            SigningTestInventory.Token(), "Renewed");
        var service = CreateService(
            db,
            FreshAdmin(admin.Id),
            Slot(token, release, renewed));
        var originalCertificateCount = token.Certificates.Count;

        var result = await service.PreviewCurrentTokenAsync(token.Id);

        Assert.True(result.Succeeded, result.Error);
        var preview = Assert.IsType<TokenMigrationPreview>(result.Preview);
        Assert.Equal(TokenMigrationMode.CurrentTokenCertificates, preview.Mode);
        Assert.Equal(token.Id, preview.Source.RegistrationId);
        Assert.Contains(preview.UnchangedFingerprints, fingerprint => fingerprint == release.Fingerprint);
        Assert.Contains(preview.MissingFingerprints, fingerprint => fingerprint == backup.Fingerprint);
        Assert.Contains(preview.NewCertificates, certificate => certificate.Fingerprint == renewed.Fingerprint);
        var missing = Assert.Single(preview.OldCertificates, certificate => certificate.CertificateId == backup.Id);
        Assert.False(missing.IsRetired);
        Assert.Equal(0, missing.Assignments.EnabledCount);
        Assert.Equal(1, missing.Assignments.DisabledCount);
        Assert.Contains("Alice", missing.Assignments.DisabledPrincipals);
        Assert.Equal(2, preview.Snapshot.Assignments.Count);
        Assert.Equal(originalCertificateCount, token.Certificates.Count);
        Assert.Null(preview.BlockingReason);
    }

    [Fact]
    public async Task PreviewCurrentToken_WhenTokenIsNotAttached_ReturnsFailure()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var token = SigningTestInventory.Token();
        var certificate = SigningTestInventory.Certificate(token, "Release");
        token.Certificates.Add(certificate);
        db.RegisteredTokens.Add(token);
        await db.SaveChangesAsync();

        var service = CreateService(db, FreshAdmin(admin.Id), failure: true);

        var result = await service.PreviewCurrentTokenAsync(token.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("inventory", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PreviewCurrentToken_WithUnreadableCertificate_FailsClosed()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var token = SigningTestInventory.Token();
        var certificate = SigningTestInventory.Certificate(token, "Release");
        token.Certificates.Add(certificate);
        db.RegisteredTokens.Add(token);
        await db.SaveChangesAsync();

        var unreadable = new TokenCertificateInfo(
            Thumbprint: null,
            Label: "Broken",
            Der: null,
            KeyId: null,
            Error: "certificate value unreadable");
        var service = CreateService(
            db,
            FreshAdmin(admin.Id),
            Slot(token, certificate, unreadable));

        var result = await service.PreviewCurrentTokenAsync(token.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("DER", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PreviewCurrentToken_WithoutChanges_ReportsNoChange()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var token = SigningTestInventory.Token();
        var certificate = SigningTestInventory.Certificate(token, "Release");
        token.Certificates.Add(certificate);
        db.RegisteredTokens.Add(token);
        await db.SaveChangesAsync();

        var service = CreateService(db, FreshAdmin(admin.Id), Slot(token, certificate));

        var result = await service.PreviewCurrentTokenAsync(token.Id);

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains("No certificate change detected", result.Preview!.BlockingReason);
        Assert.Empty(result.Preview.MissingFingerprints);
        Assert.Empty(result.Preview.ReactivatableFingerprints);
    }

    private static SealForgeDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase($"AdminTokenMigration-{Guid.NewGuid()}")
            .Options;
        return new SealForgeDbContext(options);
    }

    private static async Task<User> AddAdminAsync(SealForgeDbContext db)
    {
        var admin = new User("Admin", isAdmin: true);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        return admin;
    }

    private static SigningAssignment Assignment(
        string name,
        Guid userId,
        TokenCertificate certificate,
        bool enabled)
    {
        var assignment = new SigningAssignment(name);
        assignment.Configure(name, userId, null, certificate.Id, enabled);
        return assignment;
    }

    private static TokenSlotInfo Slot(RegisteredToken token, params object[] certificates)
        => new(
            token.SlotId,
            token.Label,
            token.Serial,
            token.Manufacturer,
            token.ModulePath,
            TokenSlotStatus.Operable,
            Certificates: certificates.Select(item => item switch
            {
                TokenCertificate certificate => new TokenCertificateInfo(
                    certificate.Thumbprint,
                    certificate.Label,
                    certificate.Der,
                    certificate.KeyId),
                TokenCertificateInfo info => info,
                _ => throw new ArgumentException("Unsupported certificate fixture.")
            }).ToArray());

    private static AdminTokenMigrationService CreateService(
        SealForgeDbContext db,
        AdminActionAuthorization authorization,
        TokenSlotInfo? slot = null,
        bool failure = false)
    {
        var inventory = new WorkerTokenSlotsService(new HttpClient(new UiHttpMessageHandler(_ =>
        {
            if (failure)
                return new HttpResponseMessage(HttpStatusCode.Conflict);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(slot!)
            };
        }))
        {
            BaseAddress = new Uri("http://localhost/")
        });

        return new AdminTokenMigrationService(
            db,
            new StubAdminActionAuthorizationService(authorization),
            new StubSessionAuthorizationGuard(),
            inventory);
    }

    private static AdminActionAuthorization FreshAdmin(Guid adminId) => new()
    {
        IsAdmin = true,
        IsMfaAuthenticated = true,
        IsMfaFresh = true,
        AdminUserId = adminId.ToString()
    };
}
