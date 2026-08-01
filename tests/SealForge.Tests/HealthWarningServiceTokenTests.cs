using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;

namespace SealForge.Tests;

/// <summary>
/// Unit tests for HealthWarningService token-health warning logic.
/// Verifies that real token-review conditions (PIN file, token status,
/// certificate thumbprint, soft-locked keys) produce the correct warning
/// codes, severities, and counts.
/// </summary>
public sealed class HealthWarningServiceTokenTests
{
    // ── Helpers ────────────────────────────────────────────────

    private static HealthWarningService CreateService(
        ITokenHealthProvider? tokenHealth = null,
        ITlsCertificateMetadataService? tlsMetadata = null)
        => new(tlsMetadata, tokenHealth);

    private static ITokenHealthProvider CreateMockProvider(
        TokenHealthSnapshot snapshot)
        => new StubTokenHealthProvider(snapshot);

    private static ITokenHealthProvider CreateFailingProvider(string message)
        => new FailingTokenHealthProvider(new InvalidOperationException(message));

    private static TokenHealthSnapshot HealthySnapshot => new(
        Status: HardwareTokenStatus.Detected,
        PinSecretFileConfigured: true,
        PinSecretFileExists: true,
        PinSecretFileReadable: true,
        PinSecretFileOwnerOnly: true,
        PinSecretFileHasContent: true,
        CertificateThumbprintMatches: true,
        SoftLockedKeyCount: 0,
        EndpointReachable: true,
        UnreachableMessage: null);

    // ── Fallback (no provider) ─────────────────────────────────

    [Fact]
    public async Task GetWarningsAsync_WithoutTokenHealthProvider_EmitsStaticTokenWarnings()
    {
        var service = CreateService(tokenHealth: null);

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w => w.Code == "TOKEN_SOFT_LOCK_ADMIN_REVIEW");
        Assert.Contains(warnings, w => w.Code == "PIN_SECRET_MISSING");
        Assert.Contains(warnings, w => w.Code == "PKCS11_MODULE_MISSING_UNLOADABLE");
    }

    // ── Endpoint unreachable ───────────────────────────────────

    [Fact]
    public async Task GetWarningsAsync_EndpointUnreachable_EmitsTokenStatusUnavailableWarning()
    {
        var snapshot = HealthySnapshot with
        {
            EndpointReachable = false,
            UnreachableMessage = "Unable to reach token status endpoint."
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w =>
            w.Code == "TOKEN_STATUS_UNAVAILABLE"
            && w.Severity == HealthWarningSeverity.Warning);
        // Must NOT emit PIN/token/thumbprint warnings when unreachable
        Assert.DoesNotContain(warnings, w => w.Code == "PIN_SECRET_MISSING");
        Assert.DoesNotContain(warnings, w => w.Code == "PIN_PERMISSIONS_TOO_BROAD");
        Assert.DoesNotContain(warnings, w => w.Code == "TOKEN_NOT_DETECTED");
        Assert.DoesNotContain(warnings, w => w.Code == "CERT_THUMBPRINT_MISMATCH");
    }

    [Fact]
    public async Task GetWarningsAsync_ProviderThrows_EmitsTokenStatusUnavailableWarning()
    {
        var service = CreateService(CreateFailingProvider("Boom"));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w =>
            w.Code == "TOKEN_STATUS_UNAVAILABLE"
            && w.Severity == HealthWarningSeverity.Warning);
    }

    // ── PIN secret file ────────────────────────────────────────

    [Fact]
    public async Task GetWarningsAsync_PinNotConfigured_EmitsPinSecretMissing()
    {
        var snapshot = HealthySnapshot with
        {
            PinSecretFileConfigured = false,
            PinSecretFileExists = false,
            PinSecretFileReadable = false,
            PinSecretFileHasContent = false
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        var pinWarning = Assert.Single(warnings, w => w.Code == "PIN_SECRET_MISSING");
        Assert.Equal(HealthWarningSeverity.Critical, pinWarning.Severity);
    }

    [Fact]
    public async Task GetWarningsAsync_PinFileMissing_EmitsPinSecretMissing()
    {
        var snapshot = HealthySnapshot with
        {
            PinSecretFileConfigured = true,
            PinSecretFileExists = false,
            PinSecretFileReadable = false,
            PinSecretFileHasContent = false
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w =>
            w.Code == "PIN_SECRET_MISSING"
            && w.Severity == HealthWarningSeverity.Critical);
    }

    [Fact]
    public async Task GetWarningsAsync_PinNotReadable_EmitsPinSecretMissing()
    {
        var snapshot = HealthySnapshot with
        {
            PinSecretFileConfigured = true,
            PinSecretFileExists = true,
            PinSecretFileReadable = false,
            PinSecretFileHasContent = true
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w => w.Code == "PIN_SECRET_MISSING");
    }

    [Fact]
    public async Task GetWarningsAsync_PinFileEmpty_EmitsPinSecretMissing()
    {
        var snapshot = HealthySnapshot with
        {
            PinSecretFileConfigured = true,
            PinSecretFileExists = true,
            PinSecretFileReadable = true,
            PinSecretFileHasContent = false
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w => w.Code == "PIN_SECRET_MISSING");
    }

    [Fact]
    public async Task GetWarningsAsync_PinPermissionsTooBroad_EmitsWarning()
    {
        // File exists, readable, has content — but not owner-only
        var snapshot = HealthySnapshot with
        {
            PinSecretFileOwnerOnly = false
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        var pinWarning = Assert.Single(warnings, w => w.Code == "PIN_PERMISSIONS_TOO_BROAD");
        Assert.Equal(HealthWarningSeverity.Warning, pinWarning.Severity);
        Assert.Contains("permissions are too broad", pinWarning.Message, StringComparison.OrdinalIgnoreCase);
        // Must NOT also emit PIN_SECRET_MISSING when only permissions are too broad
        Assert.DoesNotContain(warnings, w => w.Code == "PIN_SECRET_MISSING");
    }

    // ── Token status ───────────────────────────────────────────

    [Fact]
    public async Task GetWarningsAsync_TokenNotDetected_EmitsWarning()
    {
        var snapshot = HealthySnapshot with
        {
            Status = HardwareTokenStatus.NotDetected
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w =>
            w.Code == "TOKEN_NOT_DETECTED"
            && w.Severity == HealthWarningSeverity.Warning);
    }

    [Fact]
    public async Task GetWarningsAsync_TokenNotConfigured_EmitsCritical()
    {
        var snapshot = HealthySnapshot with
        {
            Status = HardwareTokenStatus.NotConfigured
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w =>
            w.Code == "TOKEN_NOT_CONFIGURED"
            && w.Severity == HealthWarningSeverity.Critical);
    }

    [Fact]
    public async Task GetWarningsAsync_TokenUnavailable_EmitsPkcs11Warning()
    {
        var snapshot = HealthySnapshot with
        {
            Status = HardwareTokenStatus.Unavailable,
            EndpointReachable = true // endpoint reachable but token unavailable
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w =>
            w.Code == "PKCS11_MODULE_MISSING_UNLOADABLE"
            && w.Severity == HealthWarningSeverity.Critical);
    }

    [Fact]
    public async Task GetWarningsAsync_TokenDetectedHealthy_NoTokenStatusWarnings()
    {
        var service = CreateService(CreateMockProvider(HealthySnapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.DoesNotContain(warnings, w =>
            w.Code == "TOKEN_NOT_DETECTED"
            || w.Code == "TOKEN_NOT_CONFIGURED"
            || w.Code == "PKCS11_MODULE_MISSING_UNLOADABLE");
    }

    // ── Certificate thumbprint ─────────────────────────────────

    [Fact]
    public async Task GetWarningsAsync_CertThumbprintMismatch_EmitsCritical()
    {
        var snapshot = HealthySnapshot with
        {
            CertificateThumbprintMatches = false
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w =>
            w.Code == "CERT_THUMBPRINT_MISMATCH"
            && w.Severity == HealthWarningSeverity.Critical);
    }

    [Fact]
    public async Task GetWarningsAsync_CertThumbprintNull_NoMismatchWarning()
    {
        // null means not evaluated — don't warn
        var snapshot = HealthySnapshot with
        {
            CertificateThumbprintMatches = null
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.DoesNotContain(warnings, w => w.Code == "CERT_THUMBPRINT_MISMATCH");
    }

    // ── Soft-locked keys ───────────────────────────────────────

    [Fact]
    public async Task GetWarningsAsync_SoftLockedSingle_EmitsCriticalWithCount()
    {
        var snapshot = HealthySnapshot with
        {
            SoftLockedKeyCount = 1
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        var lockWarning = Assert.Single(warnings, w => w.Code == "TOKEN_SOFT_LOCK_ADMIN_REVIEW");
        Assert.Equal(HealthWarningSeverity.Critical, lockWarning.Severity);
        Assert.Contains("1 signing token", lockWarning.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("is soft-locked", lockWarning.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetWarningsAsync_SoftLockedMultiple_EmitsCriticalWithCount()
    {
        var snapshot = HealthySnapshot with
        {
            SoftLockedKeyCount = 3
        };
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        var lockWarning = Assert.Single(warnings, w => w.Code == "TOKEN_SOFT_LOCK_ADMIN_REVIEW");
        Assert.Contains("3 signing token", lockWarning.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("are soft-locked", lockWarning.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetWarningsAsync_NoSoftLocked_NoLockWarning()
    {
        var service = CreateService(CreateMockProvider(HealthySnapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.DoesNotContain(warnings, w => w.Code == "TOKEN_SOFT_LOCK_ADMIN_REVIEW");
    }

    // ── Soft-locked keys still shown when endpoint unreachable ─

    [Fact]
    public async Task GetWarningsAsync_EndpointUnreachableButSoftLocked_EmitsBoth()
    {
        var snapshot = new TokenHealthSnapshot(
            Status: HardwareTokenStatus.Unavailable,
            PinSecretFileConfigured: false,
            PinSecretFileExists: false,
            PinSecretFileReadable: false,
            PinSecretFileOwnerOnly: false,
            PinSecretFileHasContent: false,
            CertificateThumbprintMatches: null,
            SoftLockedKeyCount: 2,
            EndpointReachable: false,
            UnreachableMessage: "Worker status endpoint timed out.");
        var service = CreateService(CreateMockProvider(snapshot));

        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w => w.Code == "TOKEN_STATUS_UNAVAILABLE");
        Assert.Contains(warnings, w => w.Code == "TOKEN_SOFT_LOCK_ADMIN_REVIEW");
        Assert.DoesNotContain(warnings, w => w.Code == "PIN_SECRET_MISSING");
    }

    // ── Static warnings preserved ──────────────────────────────

    [Fact]
    public async Task GetWarningsAsync_WithTokenHealthProvider_StillEmitsStaticNonTokenWarnings()
    {
        var service = CreateService(CreateMockProvider(HealthySnapshot));

        var warnings = await service.GetWarningsAsync();

        // Non-token static warnings
        Assert.Contains(warnings, w => w.Code == "SETUP_INCOMPLETE");
        Assert.Contains(warnings, w => w.Code == "JSIGN_UNAVAILABLE");
        Assert.Contains(warnings, w => w.Code == "TIMESTAMP_UNAVAILABLE");
        Assert.Contains(warnings, w => w.Code == "VERIFICATION_UNAVAILABLE");
        Assert.Contains(warnings, w => w.Code == "HTTPS_URL_MISCONFIG");
        Assert.Contains(warnings, w => w.Code == "ADMIN_MFA_SETUP_MISSING");
        Assert.Contains(warnings, w => w.Code == "NOOP_SCANNER_ACTIVE");
        Assert.Contains(warnings, w => w.Code == "WORKER_PRIVILEGED");
        Assert.Contains(warnings, w => w.Code == "SERVICE_RUNNING");
    }

    // ── Fully healthy token: no token warnings ─────────────────

    [Fact]
    public async Task GetWarningsAsync_FullyHealthy_NoTokenWarningsAtAll()
    {
        var service = CreateService(CreateMockProvider(HealthySnapshot));

        var warnings = await service.GetWarningsAsync();

        var tokenCodes = warnings
            .Where(w => w.Code.StartsWith("TOKEN_", StringComparison.Ordinal)
                     || w.Code == "PIN_SECRET_MISSING"
                     || w.Code == "PIN_PERMISSIONS_TOO_BROAD"
                     || w.Code == "CERT_THUMBPRINT_MISMATCH"
                     || w.Code == "PKCS11_MODULE_MISSING_UNLOADABLE")
            .ToList();

        Assert.Empty(tokenCodes);
    }

    // ── Stub implementations ───────────────────────────────────

    private sealed class StubTokenHealthProvider : ITokenHealthProvider
    {
        private readonly TokenHealthSnapshot _snapshot;

        public StubTokenHealthProvider(TokenHealthSnapshot snapshot)
        {
            _snapshot = snapshot;
        }

        public Task<TokenHealthSnapshot> GetTokenHealthAsync()
            => Task.FromResult(_snapshot);
    }

    private sealed class FailingTokenHealthProvider : ITokenHealthProvider
    {
        private readonly Exception _exception;

        public FailingTokenHealthProvider(Exception exception)
        {
            _exception = exception;
        }

        public Task<TokenHealthSnapshot> GetTokenHealthAsync()
            => throw _exception;
    }
}
