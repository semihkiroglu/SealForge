using System.Net;
using System.Net.Sockets;
using SealForge.Application.Interfaces;

namespace SealForge.Web.Middleware;

/// <summary>
/// Middleware that reads X-SealForge-Tls-* headers from the trusted reverse
/// proxy and forwards them to the TLS metadata service for caching and
/// fingerprint-change detection. Headers from untrusted (public) remote IPs
/// are silently ignored.
///
/// Required headers (all provided by nginx in the deployment:
/// X-SealForge-Tls-Mode, X-SealForge-Tls-Subject, X-SealForge-Tls-Issuer,
/// X-SealForge-Tls-Not-Before, X-SealForge-Tls-Not-After,
/// X-SealForge-Tls-Fingerprint-Sha256, X-SealForge-Tls-San-Matches-Public-Url,
/// X-SealForge-Tls-Self-Signed.
/// </summary>
public class TlsMetadataMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ITlsCertificateMetadataService _tlsService;

    public TlsMetadataMiddleware(RequestDelegate next, ITlsCertificateMetadataService tlsService)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _tlsService = tlsService ?? throw new ArgumentNullException(nameof(tlsService));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Only accept TLS metadata headers from trusted/internal remote IPs
        var remoteIp = context.Connection.RemoteIpAddress;
        if (remoteIp is not null && IsTrustedRemoteIp(remoteIp))
        {
            var headers = context.Request.Headers;

            var mode = headers["X-SealForge-Tls-Mode"].FirstOrDefault();
            var subject = headers["X-SealForge-Tls-Subject"].FirstOrDefault();
            var issuer = headers["X-SealForge-Tls-Issuer"].FirstOrDefault();
            var notBefore = headers["X-SealForge-Tls-Not-Before"].FirstOrDefault();
            var notAfter = headers["X-SealForge-Tls-Not-After"].FirstOrDefault();
            var fingerprint = headers["X-SealForge-Tls-Fingerprint-Sha256"].FirstOrDefault();
            var sanMatchStr = headers["X-SealForge-Tls-San-Matches-Public-Url"].FirstOrDefault();
            var selfSignedStr = headers["X-SealForge-Tls-Self-Signed"].FirstOrDefault();

            // Require at least the fingerprint to consider it a valid TLS metadata header set
            if (!string.IsNullOrWhiteSpace(fingerprint))
            {
                var sanMatches = string.Equals(sanMatchStr, "true", StringComparison.OrdinalIgnoreCase);
                var selfSigned = string.Equals(selfSignedStr, "true", StringComparison.OrdinalIgnoreCase);

                var metadata = new TlsCertificateMetadata
                {
                    Mode = mode ?? string.Empty,
                    Subject = subject ?? string.Empty,
                    Issuer = issuer ?? string.Empty,
                    NotBefore = notBefore ?? string.Empty,
                    NotAfter = notAfter ?? string.Empty,
                    FingerprintSha256 = fingerprint,
                    SanMatchesPublicUrl = sanMatches,
                    SelfSigned = selfSigned
                };

                _tlsService.Observe(metadata);
            }
        }

        await _next(context);
    }

    /// <summary>
    /// Returns true if the remote IP is considered trusted/internal:
    /// loopback, RFC1918 private IPv4, IPv6 loopback, link-local, or unique-local.
    /// </summary>
    public static bool IsTrustedRemoteIp(IPAddress ip)
    {
        if (ip == null)
            return false;

        if (IPAddress.IsLoopback(ip))
            return true;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            // 10.0.0.0/8
            if (bytes[0] == 10)
                return true;
            // 172.16.0.0/12
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                return true;
            // 192.168.0.0/16
            if (bytes[0] == 192 && bytes[1] == 168)
                return true;
        }
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = ip.GetAddressBytes();
            // ::1 (loopback)
            if (bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0 && bytes[3] == 0 &&
                bytes[4] == 0 && bytes[5] == 0 && bytes[6] == 0 && bytes[7] == 0 &&
                bytes[8] == 0 && bytes[9] == 0 && bytes[10] == 0 && bytes[11] == 0 &&
                bytes[12] == 0 && bytes[13] == 0 && bytes[14] == 0 && bytes[15] == 1)
            {
                return true;
            }
            // fe80::/10 (link-local)
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80)
                return true;
            // fc00::/7 (unique-local)
            if ((bytes[0] & 0xFE) == 0xFC)
                return true;
        }

        return false;
    }
}
