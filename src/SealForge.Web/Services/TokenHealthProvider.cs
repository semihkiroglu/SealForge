using Microsoft.EntityFrameworkCore;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

/// <summary>
/// Real implementation of <see cref="ITokenHealthProvider"/> that gathers
/// token-status data from <see cref="WorkerTokenStatusService"/> and
/// soft-locked key counts from <see cref="SealForgeDbContext"/>.
/// </summary>
public sealed class TokenHealthProvider : ITokenHealthProvider
{
    private readonly WorkerTokenStatusService _tokenStatus;
    private readonly SealForgeDbContext _db;

    public TokenHealthProvider(
        WorkerTokenStatusService tokenStatus,
        SealForgeDbContext db)
    {
        _tokenStatus = tokenStatus ?? throw new ArgumentNullException(nameof(tokenStatus));
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<TokenHealthSnapshot> GetTokenHealthAsync()
    {
        HardwareTokenStatusResponse tokenResponse;
        bool endpointReachable;
        string? unreachableMessage = null;

        try
        {
            tokenResponse = await _tokenStatus.GetStatusAsync();
            endpointReachable = tokenResponse.Status != HardwareTokenStatus.Unavailable
                || tokenResponse.Message?.StartsWith("Worker status endpoint") == false;
            // If the service itself returned Unavailable because the endpoint
            // was actually unreachable (our catch block or HTTP error), mark it.
            if (tokenResponse.Status == HardwareTokenStatus.Unavailable
                && tokenResponse.Message is not null
                && tokenResponse.Message.StartsWith("Worker status endpoint"))
            {
                endpointReachable = false;
                unreachableMessage = tokenResponse.Message;
            }
            else if (tokenResponse.Status == HardwareTokenStatus.Unavailable
                     && tokenResponse.Message is not null)
            {
                // Some other Unavailable reason — endpoint was reachable
                endpointReachable = true;
            }
            else
            {
                endpointReachable = true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // WorkerTokenStatusService already catches most exceptions,
            // but guard against any unhandled ones.
            tokenResponse = HardwareTokenStatusResponse.Unavailable(
                "Unable to reach token status endpoint.");
            endpointReachable = false;
            unreachableMessage = "Unable to reach token status endpoint.";
        }

        int softLockedCount = 0;
        try
        {
            softLockedCount = await _db.KeyAccessStates
                .CountAsync(k => k.IsLocked);
        }
        catch
        {
            // If DB is unavailable, report 0 — the health warning about the DB
            // itself will come from other checks.
        }

        return new TokenHealthSnapshot(
            Status: tokenResponse.Status,
            PinSecretFileConfigured: tokenResponse.PinSecretFileConfigured,
            PinSecretFileExists: tokenResponse.PinSecretFileExists,
            PinSecretFileReadable: tokenResponse.PinSecretFileReadable,
            PinSecretFileOwnerOnly: tokenResponse.PinSecretFileOwnerOnly,
            PinSecretFileHasContent: tokenResponse.PinSecretFileHasContent,
            CertificateThumbprintMatches: tokenResponse.CertificateThumbprintMatches,
            SoftLockedKeyCount: softLockedCount,
            EndpointReachable: endpointReachable,
            UnreachableMessage: unreachableMessage,
            JsignAvailable: tokenResponse.Tools?.JsignAvailable ?? true,
            VerificationAvailable: tokenResponse.Tools?.VerificationAvailable ?? true,
            TimestampReachable: tokenResponse.TimestampReachable);
    }
}
