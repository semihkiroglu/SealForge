using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class AdminTokenConfigurationServiceTests
{
    [Fact]
    public async Task RegisterAsync_EnrollsMatchingWorkerTokenWithFullCertificateInventoryAndAudits()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var release = CertificateInfo("Release");
        var backup = CertificateInfo("Backup");
        // The third inventory entry is the very same object: a duplicate fingerprint
        // is allowed while label and key id agree, and is collapsed to one record.
        var token = TokenSlot(release, backup, release);
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(token));

        var result = await service.RegisterAsync(token);

        Assert.True(result.Succeeded, result.Error);

        var registration = await service.GetRegistrationAsync();
        Assert.NotNull(registration);
        Assert.Equal("SealForge Test Token", registration.TokenLabel);
        Assert.Equal("02956272", registration.TokenSerial);
        Assert.Equal("SafeNet", registration.TokenManufacturer);
        // Every readable certificate is inventoried; none is selected as a default.
        Assert.Equal(2, registration.Certificates.Count);
        Assert.Contains(registration.Certificates, certificate => certificate.Thumbprint == release.Thumbprint);
        Assert.Contains(registration.Certificates, certificate => certificate.Thumbprint == backup.Thumbprint);

        var persisted = await db.RegisteredTokens.Include(item => item.Certificates).SingleAsync();
        Assert.True(persisted.Enabled);
        Assert.Equal(2, persisted.Certificates.Count);

        Assert.Contains(audit.Records, record =>
            record.EventType == "TokenConfigurationRegistered" &&
            record.Outcome == AuditOutcomes.Success &&
            record.ActorUserId == admin.Id &&
            record.Metadata is not null &&
            record.Metadata["certificateCount"] is 2);
    }

    [Fact]
    public async Task RegisterAsync_RejectsTokenWithoutCertificateInventory()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(TokenSlot()));

        var result = await service.RegisterAsync(TokenSlot());

        Assert.False(result.Succeeded);
        Assert.Null(await service.GetRegistrationAsync());
        Assert.Empty(await db.RegisteredTokens.ToListAsync());
        Assert.Empty(await db.TokenCertificates.ToListAsync());
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RegisterAsync_RejectsCertificateReadErrorWithoutDatabaseChange()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var audit = new StubAuditService();
        var token = TokenSlot(
            CertificateInfo("Release"),
            new TokenCertificateInfo(null, "unreadable", Error: "CKR_FUNCTION_FAILED"));
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(token));

        var result = await service.RegisterAsync(token);

        Assert.False(result.Succeeded);
        Assert.Contains("missing its public DER data", result.Error);
        Assert.Empty(await db.RegisteredTokens.ToListAsync());
        Assert.Empty(await db.TokenCertificates.ToListAsync());
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RegisterAsync_RejectsAmbiguousDuplicateCertificatesWithoutDatabaseChange()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var audit = new StubAuditService();
        var release = CertificateInfo("Release");
        // Same fingerprint but a different label: ambiguous object, not a duplicate.
        var token = TokenSlot(release, release with { Label = "same-fingerprint-different-label" });
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(token));

        var result = await service.RegisterAsync(token);

        Assert.False(result.Succeeded);
        Assert.Contains("ambiguous duplicate", result.Error);
        Assert.Empty(await db.RegisteredTokens.ToListAsync());
        Assert.Empty(await db.TokenCertificates.ToListAsync());
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RegisterAsync_RejectsWhenWorkerInventoryHasNoUniqueMatch()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var audit = new StubAuditService();
        var requested = TokenSlot(CertificateInfo("Release"));
        var otherToken = requested with { SlotId = 4, Serial = "OTHER-SERIAL" };
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(otherToken));

        var result = await service.RegisterAsync(requested);

        Assert.False(result.Succeeded);
        Assert.Contains("unexpected response", result.Error);
        Assert.Empty(await db.RegisteredTokens.ToListAsync());
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RegisterAsync_RejectsWhenWorkerInventoryReportsTheSameTokenTwice()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var audit = new StubAuditService();
        var token = TokenSlot(CertificateInfo("Release"));
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(token, token));

        var result = await service.RegisterAsync(token);

        Assert.False(result.Succeeded);
        Assert.Contains("unexpected response", result.Error);
        Assert.Empty(await db.RegisteredTokens.ToListAsync());
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RegisterAsync_WhenATokenIsAlreadyEnrolled_FailsWithoutDatabaseChange()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        SeedRegistration(db);
        var registrationCount = await db.RegisteredTokens.CountAsync();
        var certificateCount = await db.TokenCertificates.CountAsync();
        var audit = new StubAuditService();
        var token = TokenSlot(CertificateInfo("Release"));
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(token));

        var result = await service.RegisterAsync(token);

        Assert.False(result.Succeeded);
        Assert.Equal(
            "V1 supports one registered physical token. Remove it before enrolling another.",
            result.Error);
        Assert.Equal(registrationCount, await db.RegisteredTokens.CountAsync());
        Assert.Equal(certificateCount, await db.TokenCertificates.CountAsync());
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RemoveAsync_RetiresEnabledRegistrationAndAudits()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var seeded = SeedRegistration(db);
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.RemoveAsync();

        Assert.True(result.Succeeded, result.Error);
        Assert.Null(await service.GetRegistrationAsync());

        var retired = await db.RegisteredTokens.SingleAsync();
        Assert.Equal(seeded.Id, retired.Id);
        Assert.False(retired.Enabled);
        // Retirement keeps the certificate inventory; it is not a deletion.
        Assert.Single(await db.TokenCertificates.ToListAsync());

        Assert.Contains(audit.Records, record =>
            record.EventType == "TokenConfigurationRemoved" &&
            record.Outcome == AuditOutcomes.Success &&
            record.ActorUserId == admin.Id);
    }

    [Fact]
    public async Task RemoveAsync_WhenNoRegistrationIsPersisted_StillSucceeds()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.RemoveAsync();

        Assert.True(result.Succeeded, result.Error);
        Assert.Null(await service.GetRegistrationAsync());
        // Nothing was retired, so the service records no removal audit.
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RemoveAsync_WithoutFreshMfaIsDeniedAndKeepsRegistration()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        SeedRegistration(db);
        var audit = new StubAuditService();
        var service = CreateService(db, StaleAdmin(admin.Id), audit);

        var result = await service.RemoveAsync();

        Assert.False(result.Succeeded);
        Assert.NotNull(await service.GetRegistrationAsync());
        Assert.True((await db.RegisteredTokens.SingleAsync()).Enabled);
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RemoveAsync_NonAdminIsDeniedAndKeepsRegistration()
    {
        await using var db = CreateDbContext();
        var nonAdmin = new User("User", "user@example.com");
        db.Users.Add(nonAdmin);
        await db.SaveChangesAsync();
        SeedRegistration(db);
        var audit = new StubAuditService();
        var service = CreateService(db, new AdminActionAuthorization
        {
            IsAdmin = false,
            IsMfaAuthenticated = true,
            IsMfaFresh = true,
            AdminUserId = nonAdmin.Id.ToString()
        }, audit);

        var result = await service.RemoveAsync();

        Assert.False(result.Succeeded);
        Assert.NotNull(await service.GetRegistrationAsync());
        Assert.Empty(audit.Records);
    }

    private static SealForgeDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase($"AdminTokenConfiguration-{Guid.NewGuid()}")
            .Options;
        return new SealForgeDbContext(options);
    }

    private static async Task<User> AddAdminAsync(SealForgeDbContext db)
    {
        var admin = new User("Admin", "admin@example.com", isAdmin: true);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        return admin;
    }

    private static RegisteredToken SeedRegistration(SealForgeDbContext db)
    {
        var token = SigningTestInventory.Token();
        token.Certificates.Add(SigningTestInventory.Certificate(token, "Release"));
        db.RegisteredTokens.Add(token);
        db.SaveChanges();
        return token;
    }

    // Real X.509 material: the service recomputes the SHA-1 of the DER and compares it.
    private static TokenCertificateInfo CertificateInfo(string label)
    {
        var certificate = SigningTestInventory.Certificate(SigningTestInventory.Token(), label);
        return new TokenCertificateInfo(certificate.Thumbprint, certificate.Label, certificate.Der, certificate.KeyId);
    }

    private static TokenSlotInfo TokenSlot(params TokenCertificateInfo[] certificates) =>
        new(0, "SealForge Test Token", "02956272", "SafeNet", "/usr/lib/pkcs11/libeToken.so",
            TokenSlotStatus.Operable, Certificates: certificates);

    private static TokenSlotsResponse SlotResponse(params TokenSlotInfo[] tokens) =>
        new(Tokens: tokens, LoadedLibraries: Array.Empty<Pkcs11LibraryInventory>(),
            CheckedAtUtc: DateTimeOffset.UtcNow);

    private static AdminTokenConfigurationService CreateService(
        SealForgeDbContext db,
        AdminActionAuthorization authorization,
        IAuditService auditService,
        TokenSlotsResponse? workerResponse = null) =>
        new(db, new StubAdminActionAuthorizationService(authorization),
            new StubSessionAuthorizationGuard(), auditService,
            new WorkerTokenSlotsService(new HttpClient(new UiHttpMessageHandler(request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/api/v1/token-enrollment-inventory", request.RequestUri?.AbsolutePath);
                var selected = System.Text.Json.JsonSerializer.Deserialize<TokenSlotInfo>(
                    request.Content!.ReadAsStringAsync().GetAwaiter().GetResult(),
                    new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
                var matches = (workerResponse ?? SlotResponse()).Tokens.Where(item =>
                    item.SlotId == selected.SlotId && item.SourceLib == selected.SourceLib &&
                    item.Serial == selected.Serial && item.Manufacturer == selected.Manufacturer).ToArray();
                return matches.Length == 1
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(matches[0]) }
                    : new HttpResponseMessage(HttpStatusCode.Conflict);
            }))
            {
                BaseAddress = new Uri("http://localhost/")
            }));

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
