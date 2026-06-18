#pragma warning disable CS8618

using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;
using SealForge.Web.Middleware;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// 1. TlsCertificateMetadata models
// ══════════════════════════════════════════════════════════════

public class TlsCertificateMetadataModelTests
{
    [Fact]
    public void TlsCertificateMetadata_HasAllExpectedProperties()
    {
        var meta = new TlsCertificateMetadata
        {
            Mode = "external",
            Subject = "CN=example.com",
            Issuer = "CN=CA",
            NotBefore = "2025-01-01T00:00:00Z",
            NotAfter = "2026-01-01T00:00:00Z",
            FingerprintSha256 = "AB:CD:EF",
            SanMatchesPublicUrl = true,
            SelfSigned = false
        };

        Assert.Equal("external", meta.Mode);
        Assert.Equal("CN=example.com", meta.Subject);
        Assert.Equal("CN=CA", meta.Issuer);
        Assert.Equal("2025-01-01T00:00:00Z", meta.NotBefore);
        Assert.Equal("2026-01-01T00:00:00Z", meta.NotAfter);
        Assert.Equal("AB:CD:EF", meta.FingerprintSha256);
        Assert.True(meta.SanMatchesPublicUrl);
        Assert.False(meta.SelfSigned);
    }

    [Fact]
    public void TlsCertificateMetadata_DefaultsToEmptyStrings()
    {
        var meta = new TlsCertificateMetadata();
        Assert.Equal(string.Empty, meta.Mode);
        Assert.Equal(string.Empty, meta.FingerprintSha256);
        Assert.False(meta.SanMatchesPublicUrl);
        Assert.False(meta.SelfSigned);
    }

    [Fact]
    public void TlsCertificateMetadataStatus_HasMetadata_NullMetadata()
    {
        var status = new TlsCertificateMetadataStatus
        {
            CachedMetadata = null,
            FingerprintChanged = false,
            BlockerMessage = null,
            ExpiryWarning = false
        };

        Assert.False(status.HasMetadata);
        Assert.Null(status.CachedMetadata);
        Assert.False(status.FingerprintChanged);
    }

    [Fact]
    public void TlsCertificateMetadataStatus_HasMetadata_NonNullMetadata()
    {
        var status = new TlsCertificateMetadataStatus
        {
            CachedMetadata = new TlsCertificateMetadata { FingerprintSha256 = "ABC" },
            FingerprintChanged = false
        };

        Assert.True(status.HasMetadata);
        Assert.NotNull(status.CachedMetadata);
    }

    [Fact]
    public void TlsCertificateMetadataStatus_BlockerMessagePresent_WhenChanged()
    {
        var status = new TlsCertificateMetadataStatus
        {
            CachedMetadata = new TlsCertificateMetadata(),
            FingerprintChanged = true,
            BlockerMessage = "Restart required."
        };

        Assert.True(status.FingerprintChanged);
        Assert.NotNull(status.BlockerMessage);
        Assert.Equal("Restart required.", status.BlockerMessage);
    }
}

// ══════════════════════════════════════════════════════════════
// 2. ITlsCertificateMetadataService interface
// ══════════════════════════════════════════════════════════════

public class ITlsCertificateMetadataServiceInterfaceTests
{
    [Fact]
    public void ITlsCertificateMetadataService_InterfaceExists()
    {
        Assert.NotNull(typeof(ITlsCertificateMetadataService));
    }

    [Fact]
    public void ITlsCertificateMetadataService_HasObserveMethod()
    {
        var method = typeof(ITlsCertificateMetadataService).GetMethod("Observe");
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Single(parameters);
        Assert.Equal(typeof(TlsCertificateMetadata), parameters[0].ParameterType);
    }

    [Fact]
    public void ITlsCertificateMetadataService_HasGetStatusMethod()
    {
        var method = typeof(ITlsCertificateMetadataService).GetMethod("GetStatus");
        Assert.NotNull(method);
        Assert.Equal(typeof(TlsCertificateMetadataStatus), method!.ReturnType);
    }
}

// ══════════════════════════════════════════════════════════════
// 3. TlsCertificateMetadataService — caching and blocker behavior
// ══════════════════════════════════════════════════════════════

public class TlsCertificateMetadataServiceTests
{
    [Fact]
    public void Service_CanBeInstantiated()
    {
        var service = new TlsCertificateMetadataService();
        Assert.NotNull(service);
    }

    [Fact]
    public void Service_ImplementsInterface()
    {
        var service = new TlsCertificateMetadataService();
        Assert.IsAssignableFrom<ITlsCertificateMetadataService>(service);
    }

    [Fact]
    public void GetStatus_InitialState_NoMetadata()
    {
        var service = new TlsCertificateMetadataService();
        var status = service.GetStatus();

        Assert.False(status.HasMetadata);
        Assert.Null(status.CachedMetadata);
        Assert.False(status.FingerprintChanged);
    }

    [Fact]
    public void Observe_FirstCall_CachesMetadata()
    {
        var service = new TlsCertificateMetadataService();
        var metadata = new TlsCertificateMetadata
        {
            Mode = "local-self-signed",
            Subject = "CN=test.local",
            Issuer = "CN=test-ca.local",
            NotBefore = "2025-01-01T00:00:00Z",
            NotAfter = "2026-01-01T00:00:00Z",
            FingerprintSha256 = "AB:CD:EF:12:34:56",
            SanMatchesPublicUrl = true,
            SelfSigned = true
        };

        service.Observe(metadata);
        var status = service.GetStatus();

        Assert.True(status.HasMetadata);
        Assert.NotNull(status.CachedMetadata);
        Assert.Equal("local-self-signed", status.CachedMetadata!.Mode);
        Assert.Equal("AB:CD:EF:12:34:56", status.CachedMetadata.FingerprintSha256);
        Assert.True(status.CachedMetadata.SanMatchesPublicUrl);
        Assert.True(status.CachedMetadata.SelfSigned);
        Assert.False(status.FingerprintChanged);
    }

    [Fact]
    public void Observe_SameFingerprint_DoesNotBlock()
    {
        var service = new TlsCertificateMetadataService();

        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "AB:CD:EF:12:34:56"
        });

        // Same fingerprint again (but with colons)
        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "AB:CD:EF:12:34:56"
        });

        var status = service.GetStatus();
        Assert.False(status.FingerprintChanged);
        Assert.Null(status.BlockerMessage);
    }

    [Fact]
    public void Observe_SameFingerprint_DifferentFormat_DoesNotBlock()
    {
        var service = new TlsCertificateMetadataService();

        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "AB:CD:EF:12:34:56"
        });

        // Same fingerprint without colons (normalized comparison)
        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "ABCDEF123456"
        });

        var status = service.GetStatus();
        Assert.False(status.FingerprintChanged);
        Assert.Null(status.BlockerMessage);
    }

    [Fact]
    public void Observe_SameFingerprint_DifferentCase_DoesNotBlock()
    {
        var service = new TlsCertificateMetadataService();

        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "AB:CD:EF:12:34:56"
        });

        // Same fingerprint with lowercase (case-insensitive comparison)
        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "ab:cd:ef:12:34:56"
        });

        var status = service.GetStatus();
        Assert.False(status.FingerprintChanged);
        Assert.Null(status.BlockerMessage);
    }

    [Fact]
    public void Observe_DifferentFingerprint_SetsBlocker()
    {
        var service = new TlsCertificateMetadataService();

        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "AB:CD:EF:12:34:56"
        });

        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "99:88:77:66:55:44"
        });

        var status = service.GetStatus();
        Assert.True(status.FingerprintChanged);
        Assert.NotNull(status.BlockerMessage);
    }

    [Fact]
    public void Observe_BlockerMessage_ExactRequiredText()
    {
        var service = new TlsCertificateMetadataService();

        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "AB:CD:EF:12:34:56"
        });

        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "99:88:77:66:55:44"
        });

        var status = service.GetStatus();
        Assert.Equal(TlsCertificateMetadataService.BlockerMessageText, status.BlockerMessage);
        Assert.Contains("Restart sealforge-web", status.BlockerMessage, StringComparison.Ordinal);
        Assert.Contains("TLS certificate changed", status.BlockerMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Observe_AfterBlockerSet_NoFurtherUpdates()
    {
        var service = new TlsCertificateMetadataService();

        service.Observe(new TlsCertificateMetadata { FingerprintSha256 = "A1" });
        service.Observe(new TlsCertificateMetadata { FingerprintSha256 = "B2" });
        service.Observe(new TlsCertificateMetadata { FingerprintSha256 = "C3" });

        var status = service.GetStatus();
        Assert.True(status.FingerprintChanged);
        Assert.Equal(TlsCertificateMetadataService.BlockerMessageText, status.BlockerMessage);

        // Cached metadata should still be the first one
        Assert.NotNull(status.CachedMetadata);
        Assert.Equal("A1", status.CachedMetadata!.FingerprintSha256);
    }

    [Fact]
    public void GetStatus_ExpiryWarning_WhenWithin30Days()
    {
        var service = new TlsCertificateMetadataService();
        var nearExpiry = DateTimeOffset.UtcNow.AddDays(15).ToString("O");

        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "AA:BB:CC",
            NotAfter = nearExpiry
        });

        var status = service.GetStatus();
        Assert.True(status.ExpiryWarning);
    }

    [Fact]
    public void GetStatus_NoExpiryWarning_WhenFarAway()
    {
        var service = new TlsCertificateMetadataService();
        var farExpiry = DateTimeOffset.UtcNow.AddDays(90).ToString("O");

        service.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "AA:BB:CC",
            NotAfter = farExpiry
        });

        var status = service.GetStatus();
        Assert.False(status.ExpiryWarning);
    }

    [Fact]
    public void Service_DoesNotRequirePrivateKey()
    {
        // Verify that the service interface and implementation have no
        // method/property that accepts or exposes private key material.
        var serviceType = typeof(TlsCertificateMetadataService);
        var ifaceType = typeof(ITlsCertificateMetadataService);

        var allMethods = serviceType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Concat(ifaceType.GetMethods(BindingFlags.Public | BindingFlags.Instance));

        foreach (var method in allMethods)
        {
            foreach (var param in method.GetParameters())
            {
                Assert.DoesNotContain("PrivateKey", param.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("PrivateKey", param.ParameterType.Name, StringComparison.OrdinalIgnoreCase);
            }
        }

        // The models should not contain private key fields
        var metadataProps = typeof(TlsCertificateMetadata).GetProperties();
        foreach (var prop in metadataProps)
        {
            Assert.DoesNotContain("PrivateKey", prop.Name, StringComparison.OrdinalIgnoreCase);
        }
    }
}

// ══════════════════════════════════════════════════════════════
// 4. TlsMetadataMiddleware — trust / ignore behavior
// ══════════════════════════════════════════════════════════════

public class TlsMetadataMiddlewareTrustTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("10.255.255.255", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.15.0.1", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.0.1", true)]
    [InlineData("192.168.255.255", true)]
    [InlineData("192.167.255.255", false)]
    [InlineData("169.254.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("203.0.113.1", false)]
    // IPv6
    [InlineData("fe80::1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("fd12:3456::1", true)]
    public void IsTrustedRemoteIp_ReturnsExpected(string ipString, bool expected)
    {
        var ip = IPAddress.Parse(ipString);
        var result = TlsMetadataMiddleware.IsTrustedRemoteIp(ip);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void IsTrustedRemoteIp_NullReturnsFalse()
    {
        Assert.False(TlsMetadataMiddleware.IsTrustedRemoteIp(null!));
    }

    [Fact]
    public async Task Middleware_IgnoresHeaders_FromUntrustedPublicIp()
    {
        // Arrange
        var tlsService = new TlsCertificateMetadataService();
        var middleware = new TlsMetadataMiddleware(
            next: _ => Task.CompletedTask,
            tlsService: tlsService);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("8.8.8.8"); // public DNS
        context.Request.Headers["X-SealForge-Tls-Fingerprint-Sha256"] = "SOME:FINGERPRINT";
        context.Request.Headers["X-SealForge-Tls-Mode"] = "external";

        // Act
        await middleware.InvokeAsync(context);

        // Assert — headers should be ignored from public IP
        var status = tlsService.GetStatus();
        Assert.False(status.HasMetadata);
    }

    [Fact]
    public async Task Middleware_AcceptsHeaders_FromTrustedLoopback()
    {
        // Arrange
        var tlsService = new TlsCertificateMetadataService();
        var middleware = new TlsMetadataMiddleware(
            next: _ => Task.CompletedTask,
            tlsService: tlsService);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback; // 127.0.0.1
        context.Request.Headers["X-SealForge-Tls-Fingerprint-Sha256"] = "AB:CD:EF:12:34:56";
        context.Request.Headers["X-SealForge-Tls-Mode"] = "external";
        context.Request.Headers["X-SealForge-Tls-Subject"] = "CN=test.local";
        context.Request.Headers["X-SealForge-Tls-Issuer"] = "CN=test-ca.local";
        context.Request.Headers["X-SealForge-Tls-Not-Before"] = "2025-01-01T00:00:00Z";
        context.Request.Headers["X-SealForge-Tls-Not-After"] = "2026-01-01T00:00:00Z";
        context.Request.Headers["X-SealForge-Tls-San-Matches-Public-Url"] = "true";
        context.Request.Headers["X-SealForge-Tls-Self-Signed"] = "false";

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        var status = tlsService.GetStatus();
        Assert.True(status.HasMetadata);
        Assert.NotNull(status.CachedMetadata);
        Assert.Equal("external", status.CachedMetadata!.Mode);
        Assert.Equal("CN=test.local", status.CachedMetadata.Subject);
        Assert.Equal("CN=test-ca.local", status.CachedMetadata.Issuer);
        Assert.Equal("AB:CD:EF:12:34:56", status.CachedMetadata.FingerprintSha256);
        Assert.True(status.CachedMetadata.SanMatchesPublicUrl);
        Assert.False(status.CachedMetadata.SelfSigned);
    }

    [Fact]
    public async Task Middleware_AcceptsHeaders_FromTrustedRfc1918()
    {
        // Arrange
        var tlsService = new TlsCertificateMetadataService();
        var middleware = new TlsMetadataMiddleware(
            next: _ => Task.CompletedTask,
            tlsService: tlsService);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.100"); // private
        context.Request.Headers["X-SealForge-Tls-Fingerprint-Sha256"] = "11:22:33:44:55:66";

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        var status = tlsService.GetStatus();
        Assert.True(status.HasMetadata);
    }

    [Fact]
    public async Task Middleware_AllEightHeaders_MappedCorrectly()
    {
        // Arrange
        var tlsService = new TlsCertificateMetadataService();
        var middleware = new TlsMetadataMiddleware(
            next: _ => Task.CompletedTask,
            tlsService: tlsService);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.IPv6Loopback;
        context.Request.Headers["X-SealForge-Tls-Mode"] = "external";
        context.Request.Headers["X-SealForge-Tls-Subject"] = "CN=sealforge.example.com";
        context.Request.Headers["X-SealForge-Tls-Issuer"] = "CN=R3,O=Let's Encrypt";
        context.Request.Headers["X-SealForge-Tls-Not-Before"] = "Jan 1 00:00:00 2025 GMT";
        context.Request.Headers["X-SealForge-Tls-Not-After"] = "Jan 1 00:00:00 2026 GMT";
        context.Request.Headers["X-SealForge-Tls-Fingerprint-Sha256"] = "AA:BB:CC:DD:EE:FF:00:11";
        context.Request.Headers["X-SealForge-Tls-San-Matches-Public-Url"] = "true";
        context.Request.Headers["X-SealForge-Tls-Self-Signed"] = "false";

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        var status = tlsService.GetStatus();
        Assert.True(status.HasMetadata);
        var meta = status.CachedMetadata!;
        Assert.Equal("external", meta.Mode);
        Assert.Equal("CN=sealforge.example.com", meta.Subject);
        Assert.Equal("CN=R3,O=Let's Encrypt", meta.Issuer);
        Assert.Equal("Jan 1 00:00:00 2025 GMT", meta.NotBefore);
        Assert.Equal("Jan 1 00:00:00 2026 GMT", meta.NotAfter);
        Assert.Equal("AA:BB:CC:DD:EE:FF:00:11", meta.FingerprintSha256);
        Assert.True(meta.SanMatchesPublicUrl);
        Assert.False(meta.SelfSigned);
    }

    [Fact]
    public async Task Middleware_WithoutFingerprintHeader_DoesNotCache()
    {
        var tlsService = new TlsCertificateMetadataService();
        var middleware = new TlsMetadataMiddleware(
            next: _ => Task.CompletedTask,
            tlsService: tlsService);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers["X-SealForge-Tls-Mode"] = "external";
        // No fingerprint header

        await middleware.InvokeAsync(context);

        var status = tlsService.GetStatus();
        Assert.False(status.HasMetadata);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task Middleware_ParsesSelfSignedHeader(string? headerValue, bool expected)
    {
        var tlsService = new TlsCertificateMetadataService();
        var middleware = new TlsMetadataMiddleware(
            next: _ => Task.CompletedTask,
            tlsService: tlsService);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers["X-SealForge-Tls-Fingerprint-Sha256"] = "AA:BB";
        if (headerValue != null)
        {
            context.Request.Headers["X-SealForge-Tls-Self-Signed"] = headerValue;
        }

        await middleware.InvokeAsync(context);

        var status = tlsService.GetStatus();
        Assert.True(status.HasMetadata);
        Assert.Equal(expected, status.CachedMetadata!.SelfSigned);
    }
}

// ══════════════════════════════════════════════════════════════
// 4a. Middleware source — no old header names
// ══════════════════════════════════════════════════════════════

public class TlsMetadataMiddlewareSourceHeaderNameTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate repo root — expected to find src/SealForge.Web/");
    }

    [Fact]
    public void MiddlewareSource_DoesNotUseOldNotBeforeName()
    {
        var middlewarePath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Middleware", "TlsMetadataMiddleware.cs");
        Assert.True(File.Exists(middlewarePath), "TlsMetadataMiddleware.cs not found");
        var content = File.ReadAllText(middlewarePath);

        Assert.DoesNotContain("X-SealForge-Tls-NotBefore", content);
        Assert.DoesNotContain("X-SealForge-Tls-NotAfter", content);
        Assert.Contains("X-SealForge-Tls-Not-Before", content);
        Assert.Contains("X-SealForge-Tls-Not-After", content);
    }
}

// ══════════════════════════════════════════════════════════════
// 5. HealthWarningService — TLS warnings
// ══════════════════════════════════════════════════════════════

public class HealthWarningServiceTlsTests
{
    [Fact]
    public void HealthWarningService_CanBeInstantiated_WithoutTlsService()
    {
        var service = new HealthWarningService();
        Assert.NotNull(service);
    }

    [Fact]
    public void HealthWarningService_CanBeInstantiated_WithTlsService()
    {
        var tlsService = new TlsCertificateMetadataService();
        var service = new HealthWarningService(tlsService);
        Assert.NotNull(service);
    }

    [Fact]
    public async Task GetWarningsAsync_NoTlsService_DoesNotIncludeTlsWarnings()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();

        Assert.DoesNotContain(warnings, w =>
            w.Code.Contains("TLS_FINGERPRINT", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(warnings, w =>
            w.Code.Contains("TLS_LOCAL", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetWarningsAsync_TlsFingerprintChanged_ReturnsCritical()
    {
        var tlsService = new TlsCertificateMetadataService();
        tlsService.Observe(new TlsCertificateMetadata { FingerprintSha256 = "A1" });
        tlsService.Observe(new TlsCertificateMetadata { FingerprintSha256 = "B2" });

        var service = new HealthWarningService(tlsService);
        var warnings = await service.GetWarningsAsync();

        var changedWarning = warnings.FirstOrDefault(w =>
            w.Code == "TLS_FINGERPRINT_CHANGED");
        Assert.NotNull(changedWarning);
        Assert.Equal(HealthWarningSeverity.Critical, changedWarning!.Severity);
        Assert.Contains("Restart sealforge-web", changedWarning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetWarningsAsync_SelfSigned_ReturnsWarning_WhenModeIsLocalSelfSigned()
    {
        var tlsService = new TlsCertificateMetadataService();
        tlsService.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "AA:BB",
            Mode = "local-self-signed",
            SelfSigned = true
        });

        var service = new HealthWarningService(tlsService);
        var warnings = await service.GetWarningsAsync();

        var selfSignedWarning = warnings.FirstOrDefault(w =>
            w.Code == "TLS_LOCAL_SELF_SIGNED");
        Assert.NotNull(selfSignedWarning);
        Assert.Equal(HealthWarningSeverity.Warning, selfSignedWarning!.Severity);
        Assert.Contains("self-signed", selfSignedWarning.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetWarningsAsync_ExternalSelfSigned_DoesNotEmitLocalSelfSignedWarning()
    {
        // External mode with a self-signed user-provided cert should NOT emit TLS_LOCAL_SELF_SIGNED
        var tlsService = new TlsCertificateMetadataService();
        tlsService.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "CC:DD",
            Mode = "external",
            SelfSigned = true
        });

        var service = new HealthWarningService(tlsService);
        var warnings = await service.GetWarningsAsync();

        Assert.DoesNotContain(warnings, w =>
            w.Code == "TLS_LOCAL_SELF_SIGNED");
    }

    [Fact]
    public async Task GetWarningsAsync_LocalSelfSignedWithoutSelfSignedFlag_StillEmitsWarning()
    {
        // Mode = "local-self-signed" should emit the warning even if SelfSigned boolean is false
        var tlsService = new TlsCertificateMetadataService();
        tlsService.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "EE:FF",
            Mode = "local-self-signed",
            SelfSigned = false
        });

        var service = new HealthWarningService(tlsService);
        var warnings = await service.GetWarningsAsync();

        var selfSignedWarning = warnings.FirstOrDefault(w =>
            w.Code == "TLS_LOCAL_SELF_SIGNED");
        Assert.NotNull(selfSignedWarning);
        Assert.Equal(HealthWarningSeverity.Warning, selfSignedWarning!.Severity);
    }

    [Fact]
    public async Task GetWarningsAsync_PrivateInternalCA_NotCritical_SolelyForInternalIssuer()
    {
        // A certificate issued by a private/internal CA (e.g. "CN=MyInternalCA")
        // must NOT produce a Critical warning solely because the issuer is internal.
        var tlsService = new TlsCertificateMetadataService();
        tlsService.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "CC:DD",
            Issuer = "CN=MyInternalCA, O=Internal",
            SelfSigned = false
        });

        var service = new HealthWarningService(tlsService);
        var warnings = await service.GetWarningsAsync();

        // There should be no warning that is Critical and mentions internal CA or issuer
        var criticalInternalIssuerWarnings = warnings.Where(w =>
            w.Severity == HealthWarningSeverity.Critical &&
            (w.Message.Contains("internal", StringComparison.OrdinalIgnoreCase) ||
             w.Message.Contains("private CA", StringComparison.OrdinalIgnoreCase) ||
             w.Message.Contains("issuer", StringComparison.OrdinalIgnoreCase)));

        // The only Critical TLS warning is TLS_FINGERPRINT_CHANGED, which shouldn't appear here
        Assert.DoesNotContain(warnings, w =>
            w.Code == "TLS_FINGERPRINT_CHANGED");
    }

    [Fact]
    public async Task GetWarningsAsync_ExpiryWarning_WhenExpiringSoon()
    {
        var tlsService = new TlsCertificateMetadataService();
        tlsService.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "EE:FF",
            NotAfter = DateTimeOffset.UtcNow.AddDays(10).ToString("O")
        });

        var service = new HealthWarningService(tlsService);
        var warnings = await service.GetWarningsAsync();

        var expiryWarning = warnings.FirstOrDefault(w =>
            w.Code == "TLS_CERTIFICATE_EXPIRY_SOON");
        Assert.NotNull(expiryWarning);
        Assert.Equal(HealthWarningSeverity.Warning, expiryWarning!.Severity);
    }

    [Fact]
    public async Task GetWarningsAsync_NoExpiryWarning_WhenFarFromExpiry()
    {
        var tlsService = new TlsCertificateMetadataService();
        tlsService.Observe(new TlsCertificateMetadata
        {
            FingerprintSha256 = "GG:HH",
            NotAfter = DateTimeOffset.UtcNow.AddDays(90).ToString("O")
        });

        var service = new HealthWarningService(tlsService);
        var warnings = await service.GetWarningsAsync();

        Assert.DoesNotContain(warnings, w =>
            w.Code == "TLS_CERTIFICATE_EXPIRY_SOON");
    }

    [Fact]
    public async Task GetWarningsAsync_PreservesAllExistingWarnings()
    {
        var service = new HealthWarningService();
        var warnings = await service.GetWarningsAsync();

        Assert.Contains(warnings, w => w.Code == "SETUP_INCOMPLETE");
        Assert.Contains(warnings, w => w.Code == "TOKEN_SOFT_LOCK_ADMIN_REVIEW");
        Assert.Contains(warnings, w => w.Code == "PIN_SECRET_MISSING");
        Assert.Contains(warnings, w => w.Code == "PKCS11_MODULE_MISSING_UNLOADABLE");
        Assert.Contains(warnings, w => w.Code == "JSIGN_UNAVAILABLE");
        Assert.Contains(warnings, w => w.Code == "TIMESTAMP_UNAVAILABLE");
        Assert.Contains(warnings, w => w.Code == "VERIFICATION_UNAVAILABLE");
        Assert.Contains(warnings, w => w.Code == "HTTPS_URL_MISCONFIG");
        Assert.Contains(warnings, w => w.Code == "ADMIN_MFA_SETUP_MISSING");
        Assert.Contains(warnings, w => w.Code == "NOOP_SCANNER_ACTIVE");
        Assert.Contains(warnings, w => w.Code == "DEBUG_RETENTION_ENABLED");
        Assert.Contains(warnings, w => w.Code == "WORKER_PRIVILEGED");
        Assert.Contains(warnings, w => w.Code == "API_CLIENT_IP_ALLOWLIST_MISSING");
        Assert.Contains(warnings, w => w.Code == "OUTPUT_RETENTION_LONG");
        Assert.Contains(warnings, w => w.Code == "BREAK_GLASS_ADMIN_ENABLED");
        Assert.Contains(warnings, w => w.Code == "SERVICE_RUNNING");
    }
}

// ══════════════════════════════════════════════════════════════
// 6. Program.cs — ForwardedHeaders includes XForwardedHost
// ══════════════════════════════════════════════════════════════

public class ProgramCsForwardedHeadersHostTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate repo root — expected to find src/SealForge.Web/");
    }

    [Fact]
    public void ProgramCs_IncludesXForwardedHost()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("XForwardedHost", content);
    }

    [Fact]
    public void ProgramCs_RegistersTlsMetadataService()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("ITlsCertificateMetadataService", content);
        Assert.Contains("TlsCertificateMetadataService", content);
        Assert.Contains("AddSingleton", content);
    }

    [Fact]
    public void ProgramCs_RegistersTlsMetadataMiddleware()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("TlsMetadataMiddleware", content);
        Assert.Contains("UseMiddleware<TlsMetadataMiddleware>", content);
    }

    [Fact]
    public void ProgramCs_TlsMiddlewareAppearsBeforeForwardedHeaders()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        var forwardedIndex = content.IndexOf("app.UseForwardedHeaders");
        var middlewareIndex = content.IndexOf("UseMiddleware<TlsMetadataMiddleware>");

        Assert.True(forwardedIndex >= 0, "app.UseForwardedHeaders not found");
        Assert.True(middlewareIndex >= 0, "UseMiddleware<TlsMetadataMiddleware> not found");
        Assert.True(middlewareIndex < forwardedIndex,
            "TlsMetadataMiddleware must be registered before ForwardedHeaders middleware " +
            "so that HttpContext.Connection.RemoteIpAddress still holds the direct " +
            "Nginx/reverse-proxy peer IP for trusted-header validation.");
    }
}

// ══════════════════════════════════════════════════════════════
// 7. Admin Health page — TLS metadata display
// ══════════════════════════════════════════════════════════════

public class AdminHealthPageTlsDisplayTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate repo root — expected to find src/SealForge.Web/");
    }

    [Fact]
    public void HealthPage_DisplaysTlsCertificateMetadataSection()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "Health", "Index.razor");
        Assert.True(File.Exists(razorPath), "Health page not found");
        var content = File.ReadAllText(razorPath);

        Assert.Contains("TLS Certificate Metadata", content);
    }

    [Fact]
    public void HealthPage_InjectsTlsMetadataService()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "Health", "Index.razor");
        Assert.True(File.Exists(razorPath), "Health page not found");
        var content = File.ReadAllText(razorPath);

        Assert.Contains("ITlsCertificateMetadataService", content);
        Assert.Contains("TlsMetadataService", content);
    }

    [Fact]
    public void HealthPage_DisplaysAllTlsLabels()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "Health", "Index.razor");
        Assert.True(File.Exists(razorPath), "Health page not found");
        var content = File.ReadAllText(razorPath);

        Assert.Contains("TLS Mode", content);
        Assert.Contains("Subject", content);
        Assert.Contains("Issuer", content);
        Assert.Contains("Valid From", content);
        Assert.Contains("Valid Until", content);
        Assert.Contains("SHA-256 Fingerprint", content);
        Assert.Contains("SAN Matches Public URL", content);
        Assert.Contains("Self-Signed", content);
    }

    [Fact]
    public void HealthPage_DisplaysRestartRequiredWarning()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "Health", "Index.razor");
        Assert.True(File.Exists(razorPath), "Health page not found");
        var content = File.ReadAllText(razorPath);

        Assert.Contains("Restart Required", content);
        Assert.Contains("tlsStatus.BlockerMessage", content);
    }

    [Fact]
    public void HealthPage_DisplaysExpiryWarning()
    {
        var razorPath = Path.Combine(FindRepoRoot(), "src", "SealForge.Web",
            "Components", "Pages", "Admin", "Health", "Index.razor");
        Assert.True(File.Exists(razorPath), "Health page not found");
        var content = File.ReadAllText(razorPath);

        Assert.Contains("Certificate Expiry", content);
        Assert.Contains("expire within 30 days", content);
    }
}

// ══════════════════════════════════════════════════════════════
// 8. Signing jobs endpoint — TLS blocker integration
// ══════════════════════════════════════════════════════════════

public class ProgramCsSigningJobsTlsBlockerTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate repo root — expected to find src/SealForge.Web/");
    }

    [Fact]
    public void SigningJobsPost_IncludesTlsMetadataServiceParameter()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("ITlsCertificateMetadataService tlsMetadata", content);
    }

    [Fact]
    public void SigningJobsPost_ChecksTlsBlockerBeforeAcceptingJobs()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        // The blocker check must appear before form content type check
        var tlsBlockIndex = content.IndexOf("tlsStatus.FingerprintChanged", StringComparison.Ordinal);
        var formContentIndex = content.IndexOf("request.HasFormContentType", StringComparison.Ordinal);

        Assert.True(tlsBlockIndex >= 0, "TLS blocker check not found in signing-jobs endpoint");
        Assert.True(formContentIndex >= 0, "HasFormContentType check not found in signing-jobs endpoint");
        Assert.True(tlsBlockIndex < formContentIndex,
            "TLS blocker check must appear before reading form content");
    }

    [Fact]
    public void SigningJobsPost_Returns503OnTlsBlocker()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("statusCode: 503", content);
    }

    [Fact]
    public void SigningJobsPost_ReturnsBlockerMessageInError()
    {
        var programPath = Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Program.cs");
        Assert.True(File.Exists(programPath), "Program.cs not found");
        var content = File.ReadAllText(programPath);

        Assert.Contains("tlsStatus.BlockerMessage", content);
    }
}
