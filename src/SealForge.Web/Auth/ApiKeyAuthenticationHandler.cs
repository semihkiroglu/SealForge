using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Auth;

/// <summary>
/// Custom authentication handler that validates API keys via
/// <c>Authorization: Bearer &lt;api-key&gt;</c> or <c>X-Api-Key</c> header.
/// Uses the existing <see cref="IApiKeyHasher"/>, <see cref="IApiClientAccessPolicy"/>,
/// and <see cref="IApiClientRateLimiter"/> to validate credentials.
/// API clients NEVER receive admin claims — they are only authenticated for non-admin use.
/// </summary>
public class ApiKeyAuthenticationHandler : AuthenticationHandler<ApiKeyAuthenticationOptions>
{
    private readonly SealForgeDbContext _db;
    private readonly IApiKeyHasher _hasher;
    private readonly IApiClientAccessPolicy _accessPolicy;
    private readonly IApiClientRateLimiter _rateLimiter;

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<ApiKeyAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        SealForgeDbContext db,
        IApiKeyHasher hasher,
        IApiClientAccessPolicy accessPolicy,
        IApiClientRateLimiter rateLimiter)
        : base(options, logger, encoder)
    {
        _db = db;
        _hasher = hasher;
        _accessPolicy = accessPolicy;
        _rateLimiter = rateLimiter;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? apiKey = null;

        // Try Authorization: Bearer <key>
        var authHeader = Request.Headers.Authorization.ToString();
        if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            apiKey = authHeader["Bearer ".Length..].Trim();
        }

        // Fall back to X-Api-Key header
        if (string.IsNullOrEmpty(apiKey))
        {
            apiKey = Request.Headers["X-Api-Key"].FirstOrDefault()?.Trim();
        }

        if (string.IsNullOrEmpty(apiKey))
        {
            return AuthenticateResult.NoResult();
        }

        // The key format is "sf_<hex>" — extract the prefix for lookup
        if (!apiKey.StartsWith("sf_", StringComparison.OrdinalIgnoreCase) || apiKey.Length < 10)
        {
            return AuthenticateResult.Fail("Invalid API key format");
        }

        var keyPrefix = apiKey[..10];

        // Find candidate API clients by prefix
        var candidates = await _db.ApiClients
            .Where(c => c.KeyPrefix == keyPrefix)
            .ToListAsync();

        // Find the matching client by validating the hash
        ApiClient? matchedClient = null;
        foreach (var candidate in candidates)
        {
            if (_hasher.Validate(apiKey, candidate.KeyHash))
            {
                matchedClient = candidate;
                break;
            }
        }

        if (matchedClient == null)
        {
            return AuthenticateResult.Fail("Invalid API key");
        }

        // Apply rate limiting
        if (!_rateLimiter.IsAllowed(matchedClient.Id))
        {
            return AuthenticateResult.Fail("Rate limit exceeded");
        }

        // Resolve remote IP for policy check
        var remoteIp = ResolveRemoteIp();

        // Validate access policy — note: isAdminEndpoint is always false for API key auth
        // because the policy layer prevents API client access to admin endpoints.
        var accessResult = _accessPolicy.ValidateAccess(matchedClient, requiredScope: string.Empty, remoteIp, isAdminEndpoint: false);
        if (!accessResult.IsAllowed)
        {
            return AuthenticateResult.Fail(accessResult.Reason);
        }

        // Build claims — API key auth NEVER gets admin claims
        // Claim types used: name, auth method, client ID
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.Name, matchedClient.Name),
            new Claim(ClaimTypes.NameIdentifier, matchedClient.Id.ToString()),
            new Claim(AuthConstants.AuthMethodClaim, AuthConstants.AuthMethodApiKey),
        };

        // Add scopes as role claims if present
        if (!string.IsNullOrEmpty(matchedClient.Scopes))
        {
            var scopes = matchedClient.Scopes.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var scope in scopes)
            {
                claims.Add(new Claim(ClaimTypes.Role, scope));
            }
        }

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);

        return AuthenticateResult.Success(ticket);
    }

    private string ResolveRemoteIp()
    {
        // Try X-Forwarded-For first (for reverse proxy setups)
        var forwardedFor = Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrEmpty(forwardedFor))
        {
            return forwardedFor.Split(',')[0].Trim();
        }

        return Request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
    }
}
