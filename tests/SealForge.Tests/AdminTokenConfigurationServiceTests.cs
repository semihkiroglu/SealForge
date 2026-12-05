using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Tests.Infrastructure.SoftHsm;
using SealForge.Web.Services;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

[Collection("SoftHsmColl")]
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
        var events = new List<string>();
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(token), events);

        var settings = new TokenOperationalSettings("https://tsa.example.test/timestamp", true);
        var result = await service.RegisterAsync(token, settings, Pin());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(new[] { "pin-store", "enroll" }, events);

        var registration = await service.GetRegistrationAsync();
        Assert.NotNull(registration);
        Assert.Equal("SealForge Test Token", registration.TokenLabel);
        Assert.Equal("02956272", registration.TokenSerial);
        Assert.Equal("SafeNet", registration.TokenManufacturer);
        Assert.Equal(settings.TimestampUrl, registration.TimestampUrl);
        Assert.True(registration.PinPersist);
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
    public async Task RefreshInventory_AddsAndRetiresCertificatesWithoutChangingRegistrationId()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var first = CertificateInfo("First");
        var second = CertificateInfo("Second");
        var initial = TokenSlot(first);
        await CreateService(db, FreshAdmin(admin.Id), new StubAuditService(), SlotResponse(initial))
            .RegisterAsync(initial, Settings(), Pin());

        var registration = await db.RegisteredTokens.Include(item => item.Certificates).SingleAsync();
        var registrationId = registration.Id;
        var refreshed = TokenSlot(first, second);
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(refreshed));

        var result = await service.RefreshInventoryAsync(registrationId, refreshed);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(registrationId, (await service.GetRegistrationAsync())!.Id);
        var active = await db.TokenCertificates.Where(item => item.RetiredAt == null).ToListAsync();
        Assert.Equal(2, active.Count);
        Assert.Contains(audit.Records, record => record.EventType == "TokenInventoryRefreshed");

        var retiredResponse = SlotResponse(TokenSlot(first));
        var retireService = CreateService(db, FreshAdmin(admin.Id), new StubAuditService(), retiredResponse);
        var retireResult = await retireService.RefreshInventoryAsync(registrationId, TokenSlot(first));

        Assert.True(retireResult.Succeeded, retireResult.Error);
        var persisted = await db.TokenCertificates.OrderBy(item => item.Label).ToListAsync();
        Assert.Single(persisted, item => item.Label == "First" && item.RetiredAt == null);
        Assert.Single(persisted, item => item.Label == "Second" && item.RetiredAt != null);
    }

    [Fact]
    public async Task RefreshInventory_RejectsDifferentPhysicalTokenIdentity()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var first = CertificateInfo("First");
        var initial = TokenSlot(first);
        await CreateService(db, FreshAdmin(admin.Id), new StubAuditService(), SlotResponse(initial))
            .RegisterAsync(initial, Settings(), Pin());
        var registration = await db.RegisteredTokens.SingleAsync();
        var different = TokenSlot(first) with { Serial = "DIFFERENT" };
        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService(), SlotResponse(different));

        var result = await service.RefreshInventoryAsync(registration.Id, different);

        Assert.False(result.Succeeded);
        Assert.Contains("does not match", result.Error);
        Assert.Empty(await db.TokenCertificates.Where(item => item.RetiredAt != null).ToListAsync());
    }

    [Fact]
    public async Task MigratePermissions_MapsByUniqueLabelAndPreservesPermissionId()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var user = new User("Permission Owner");
        var oldToken = new RegisteredToken(1, "/usr/lib/pkcs11/old.so", "Old Token", "OLD", "Vendor");
        oldToken.Retire();
        var oldCertificate = new TokenCertificate(oldToken.Id, "Code Signing",
            SigningTestInventory.Certificate(SigningTestInventory.Token(), "Old Release").Der, "A1");
        oldToken.Certificates.Add(oldCertificate);
        var newToken = new RegisteredToken(2, "/usr/lib/pkcs11/new.so", "New Token", "NEW", "Vendor");
        var newCertificate = new TokenCertificate(newToken.Id, "Code Signing",
            SigningTestInventory.Certificate(SigningTestInventory.Token(), "New Release").Der, "B2");
        newToken.Certificates.Add(newCertificate);
        var assignment = new SigningAssignment("Release signing");
        assignment.Configure("Release signing", user.Id, null, oldCertificate.Id, enabled: true);
        db.AddRange(user, oldToken, newToken, assignment);
        await db.SaveChangesAsync();
        var revision = assignment.Revision;

        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService());
        var result = await service.MigratePermissionsFromPreviousAsync(newToken.Id);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(newCertificate.Id, assignment.TokenCertificateId);
        Assert.NotEqual(revision, assignment.Revision);
        Assert.True(assignment.Enabled);
        Assert.Contains("1 updated", result.Warning);
    }

    [SoftHsmFact]
    public async Task MigratePermissions_WithRealSoftHsmTokenReplacement_ValidatesNewPrivateKey()
    {
        if (!SoftHsmPkcs11TestToken.IsAvailable())
            return;

        var root = Directory.CreateTempSubdirectory("sealforge-replacement-").FullName;
        try
        {
            SoftHsmTestCertificate oldCertificateData;
            ulong oldSlot;
            string oldModulePath;
            string oldSerial;
            string oldManufacturer;
            await using (var oldToken = await SoftHsmPkcs11TestToken.CreateAsync("replacement-old"))
            {
                oldCertificateData = oldToken.AddCertificate(
                    "Code Signing", [0xA1, 0xB2], "Replacement Old");
                oldSlot = oldToken.SlotId;
                oldModulePath = oldToken.ModulePath;
                oldSerial = oldToken.TokenSerial;
                oldManufacturer = oldToken.TokenManufacturer;
            }

            await using var newToken = await SoftHsmPkcs11TestToken.CreateAsync("replacement-new");
            var newCertificateData = newToken.AddCertificate(
                "Code Signing", [0xC3, 0xD4], "Replacement New");

            await using var db = CreateDbContext();
            var admin = await AddAdminAsync(db);
            var user = new User("Permission Owner");
            var oldTokenRow = new RegisteredToken(
                oldSlot, oldModulePath, "Old Token", oldSerial, oldManufacturer);
            oldTokenRow.Retire();
            var oldCertificate = new TokenCertificate(
                oldTokenRow.Id, "Code Signing", oldCertificateData.Der, oldCertificateData.CkaIdHex);
            oldTokenRow.Certificates.Add(oldCertificate);
            var newTokenRow = new RegisteredToken(
                newToken.SlotId, newToken.ModulePath, "New Token",
                newToken.TokenSerial, newToken.TokenManufacturer);
            var newCertificate = new TokenCertificate(
                newTokenRow.Id, "Code Signing", newCertificateData.Der, newCertificateData.CkaIdHex);
            newTokenRow.Certificates.Add(newCertificate);
            var assignment = new SigningAssignment("Release signing");
            assignment.Configure("Release signing", user.Id, null, oldCertificate.Id, enabled: true);
            db.AddRange(user, oldTokenRow, newTokenRow, assignment);
            await db.SaveChangesAsync();
            var revision = assignment.Revision;

            using var pinStore = Pkcs11ExactTargetValidationTests.CreatePinStore(root, newToken.TokenPin);
            var service = CreateService(
                db, FreshAdmin(admin.Id), new StubAuditService(),
                keyVerifier: new SoftHsmKeyVerifier(new Pkcs11KeyAccessProvider(pinStore)));

            var result = await service.MigratePermissionsFromPreviousAsync(newTokenRow.Id);

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(newCertificate.Id, assignment.TokenCertificateId);
            Assert.NotEqual(revision, assignment.Revision);
            Assert.True(assignment.Enabled);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    private sealed class SoftHsmKeyVerifier(Pkcs11KeyAccessProvider provider) : ICertificateKeyVerifier
    {
        public Task<KeyAccessResult> VerifyAsync(
            SigningTarget target, CancellationToken cancellationToken = default)
            => provider.SelectKeyAsync(target, cancellationToken);
    }

    [Fact]
    public async Task MigratePermissions_AbortsWhenLabelMatchIsAmbiguous()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var oldToken = new RegisteredToken(1, "/usr/lib/pkcs11/old.so", "Old Token", "OLD", "Vendor");
        oldToken.Retire();
        var oldCertificate = new TokenCertificate(oldToken.Id, "Shared",
            SigningTestInventory.Certificate(SigningTestInventory.Token(), "Old Shared").Der, "A1");
        oldToken.Certificates.Add(oldCertificate);
        var newToken = new RegisteredToken(2, "/usr/lib/pkcs11/new.so", "New Token", "NEW", "Vendor");
        newToken.Certificates.Add(new TokenCertificate(newToken.Id, "Shared",
            SigningTestInventory.Certificate(SigningTestInventory.Token(), "New Shared 1").Der, "B1"));
        newToken.Certificates.Add(new TokenCertificate(newToken.Id, "Shared",
            SigningTestInventory.Certificate(SigningTestInventory.Token(), "New Shared 2").Der, "B2"));
        db.AddRange(oldToken, newToken);
        await db.SaveChangesAsync();

        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService());
        var result = await service.MigratePermissionsFromPreviousAsync(newToken.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("exactly one match", result.Error);
    }

    [Fact]
    public async Task MigratePermissions_AbortsWhenLiveKeyValidationFails()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var user = new User("Permission Owner");
        var oldToken = new RegisteredToken(1, "/usr/lib/pkcs11/old.so", "Old Token", "OLD", "Vendor");
        oldToken.Retire();
        var oldCertificate = new TokenCertificate(oldToken.Id, "Code Signing",
            SigningTestInventory.Certificate(SigningTestInventory.Token(), "Old Release").Der, "A1");
        oldToken.Certificates.Add(oldCertificate);
        var newToken = new RegisteredToken(2, "/usr/lib/pkcs11/new.so", "New Token", "NEW", "Vendor");
        var newCertificate = new TokenCertificate(newToken.Id, "Code Signing",
            SigningTestInventory.Certificate(SigningTestInventory.Token(), "New Release").Der, "B2");
        newToken.Certificates.Add(newCertificate);
        var assignment = new SigningAssignment("Release signing");
        assignment.Configure("Release signing", user.Id, null, oldCertificate.Id, enabled: true);
        db.AddRange(user, oldToken, newToken, assignment);
        await db.SaveChangesAsync();

        var service = CreateService(db, FreshAdmin(admin.Id), new StubAuditService(),
            keyVerifier: new FailingCertificateKeyVerifier());
        var result = await service.MigratePermissionsFromPreviousAsync(newToken.Id);

        Assert.False(result.Succeeded);
        Assert.Contains("live private-key validation", result.Error);
        Assert.Equal(oldCertificate.Id, assignment.TokenCertificateId);
    }

    [Fact]
    public async Task RegisterAsync_RejectsTokenWithoutCertificateInventory()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit, SlotResponse(TokenSlot()));

        var result = await service.RegisterAsync(TokenSlot(), Settings(), Pin());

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

        var result = await service.RegisterAsync(token, Settings(), Pin());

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

        var result = await service.RegisterAsync(token, Settings(), Pin());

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

        var result = await service.RegisterAsync(requested, Settings(), Pin());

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

        var result = await service.RegisterAsync(token, Settings(), Pin());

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

        var result = await service.RegisterAsync(token, Settings(), Pin());

        Assert.False(result.Succeeded);
        Assert.Equal(
            "V1 supports one registered signing token. Remove it before enrolling another.",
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

        var result = await service.RemoveAsync(seeded.Id);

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
    public async Task RemoveAsync_WhenNoRegistrationIsPersisted_RejectsTheStaleRequest()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.RemoveAsync(Guid.NewGuid());

        Assert.False(result.Succeeded);
        Assert.Contains("stale", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Null(await service.GetRegistrationAsync());
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RemoveAsync_WithoutFreshMfaIsDeniedAndKeepsRegistration()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var seeded = SeedRegistration(db);
        var audit = new StubAuditService();
        var service = CreateService(db, StaleAdmin(admin.Id), audit);

        var result = await service.RemoveAsync(seeded.Id);

        Assert.False(result.Succeeded);
        Assert.NotNull(await service.GetRegistrationAsync());
        Assert.True((await db.RegisteredTokens.SingleAsync()).Enabled);
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task RemoveAsync_NonAdminIsDeniedAndKeepsRegistration()
    {
        await using var db = CreateDbContext();
        var nonAdmin = new User("User");
        db.Users.Add(nonAdmin);
        await db.SaveChangesAsync();
        var seeded = SeedRegistration(db);
        var audit = new StubAuditService();
        var service = CreateService(db, new AdminActionAuthorization
        {
            IsAdmin = false,
            IsMfaAuthenticated = true,
            IsMfaFresh = true,
            AdminUserId = nonAdmin.Id.ToString()
        }, audit);

        var result = await service.RemoveAsync(seeded.Id);

        Assert.False(result.Succeeded);
        Assert.NotNull(await service.GetRegistrationAsync());
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task ReEnableKeyAccessAsync_RequiresFreshAdminAndRecordsAudit()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var seeded = SeedRegistration(db);
        var state = new KeyAccessState($"token:{seeded.Id:N}", seeded.Label);
        state.SoftLock("CKR_PIN_LOCKED");
        db.KeyAccessStates.Add(state);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();

        var stale = await CreateService(db, StaleAdmin(admin.Id), audit)
            .ReEnableKeyAccessAsync(state.Id, KeyAccessState.ReEnableConfirmationPhrase);
        Assert.False(stale.Succeeded);
        Assert.True(state.IsLocked);

        var result = await CreateService(db, FreshAdmin(admin.Id), audit)
            .ReEnableKeyAccessAsync(state.Id, KeyAccessState.ReEnableConfirmationPhrase);

        Assert.True(result.Succeeded, result.Error);
        Assert.False(state.IsLocked);
        Assert.Contains(audit.Records, record =>
            record.EventType == "TokenReEnabled" &&
            record.ActorUserId == admin.Id &&
            record.Outcome == AuditOutcomes.Success);
    }

    [Fact]
    public async Task UpdateSettingsAsync_RejectsClearingTimestampOnceConfigured()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var seeded = SeedRegistration(db);
        seeded.SetOperationalSettings("https://tsa.example.test/timestamp", false);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.UpdateSettingsAsync(
            seeded.Id,
            new TokenOperationalSettings("https://tsa.example.test/timestamp", false),
            new TokenOperationalSettings(string.Empty, false));

        Assert.False(result.Succeeded);
        Assert.Contains("cannot be cleared", result.Error);
        Assert.Equal("https://tsa.example.test/timestamp", (await service.GetRegistrationAsync())!.TimestampUrl);
        Assert.Empty(audit.Records);
    }

    [Fact]
    public async Task UpdateSettingsAsync_SavesPinPersistWithoutChangingTimestamp()
    {
        await using var db = CreateDbContext();
        var admin = await AddAdminAsync(db);
        var seeded = SeedRegistration(db);
        seeded.SetOperationalSettings("https://tsa.example.test/timestamp", false);
        await db.SaveChangesAsync();
        var audit = new StubAuditService();
        var service = CreateService(db, FreshAdmin(admin.Id), audit);

        var result = await service.UpdateSettingsAsync(
            seeded.Id,
            new TokenOperationalSettings("https://tsa.example.test/timestamp", false),
            new TokenOperationalSettings("https://tsa.example.test/timestamp", true));

        Assert.True(result.Succeeded, result.Error);
        var registration = await service.GetRegistrationAsync();
        Assert.True(registration!.PinPersist);
        Assert.Equal("https://tsa.example.test/timestamp", registration.TimestampUrl);
        Assert.Contains(audit.Records, record => record.EventType == "TokenConfigurationSettingsChanged");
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
        var admin = new User("Admin", isAdmin: true);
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
        TokenSlotsResponse? workerResponse = null,
        List<string>? events = null,
        ICertificateKeyVerifier? keyVerifier = null)
    {
        var authorizationService = new StubAdminActionAuthorizationService(authorization);
        var inventory = new WorkerTokenSlotsService(new HttpClient(new UiHttpMessageHandler(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/v1/token-enrollment-inventory", request.RequestUri?.AbsolutePath);
            var selected = System.Text.Json.JsonSerializer.Deserialize<TokenSlotInfo>(
                request.Content!.ReadAsStringAsync().GetAwaiter().GetResult(),
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            events?.Add("enroll");
            var matches = (workerResponse ?? SlotResponse()).Tokens.Where(item =>
                item.SlotId == selected.SlotId && item.SourceLib == selected.SourceLib &&
                item.Serial == selected.Serial && item.Manufacturer == selected.Manufacturer).ToArray();
            return matches.Length == 1
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(matches[0]) }
                : new HttpResponseMessage(HttpStatusCode.Conflict);
        }))
        {
            BaseAddress = new Uri("http://localhost/")
        });
        var pinSecrets = new WorkerPinSecretService(
            new HttpClient(new UiHttpMessageHandler(request =>
            {
                if (request.Method == HttpMethod.Put)
                {
                    events?.Add("pin-store");
                    return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PinStoreOperationResponse(true))
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK);
            }))
            {
                BaseAddress = new Uri("http://localhost/")
            },
            authorizationService);

        return new AdminTokenConfigurationService(
            db,
            authorizationService,
            new StubSessionAuthorizationGuard(),
            inventory,
            pinSecrets,
            keyVerifier ?? new StubCertificateKeyVerifier(),
            new TestScopeFactory(db, auditService));
    }

    private static TokenOperationalSettings Settings() => new(string.Empty, false);

    private static EncryptedPinBlob Pin() => new("key", "wrapped", "nonce", "cipher");

    private sealed class TestScopeFactory(SealForgeDbContext db, IAuditService audit) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new TestScope(db, audit);

        private sealed class TestScope(SealForgeDbContext db, IAuditService audit)
            : IServiceScope, IServiceProvider
        {
            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type serviceType) =>
                serviceType == typeof(SealForgeDbContext) ? db
                : serviceType == typeof(IAuditService) ? audit
                : null;

            public void Dispose()
            {
            }
        }
    }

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


internal sealed class StubCertificateKeyVerifier : ICertificateKeyVerifier
{
    public Task<KeyAccessResult> VerifyAsync(SigningTarget target, CancellationToken cancellationToken = default)
        => Task.FromResult(new KeyAccessResult(true, target.KeyId, CertificateLabel: target.CertificateLabel));
}


internal sealed class FailingCertificateKeyVerifier : ICertificateKeyVerifier
{
    public Task<KeyAccessResult> VerifyAsync(SigningTarget target, CancellationToken cancellationToken = default)
        => Task.FromResult(new KeyAccessResult(false, Message: "validation failed"));
}
