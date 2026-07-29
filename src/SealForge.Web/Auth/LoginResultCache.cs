using System.Collections.Concurrent;
using System.Security.Claims;

namespace SealForge.Web.Auth;

/// <summary>
/// Temporary in-memory cache for login results.
/// Blazor Server interactive components cannot call HttpContext.SignInAsync
/// directly because the response has already started. The Blazor page
/// stores the ClaimsPrincipal here with a nonce, then redirects (forceLoad)
/// to a minimal API endpoint that retrieves the principal from the cache
/// and calls SignInAsync on a fresh HTTP context.
/// Entries expire after 30 seconds as a safety net.
/// </summary>
public class LoginResultCache
{
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();
    private static readonly TimeSpan EntryTtl = TimeSpan.FromSeconds(30);

    private sealed record CacheEntry(ClaimsPrincipal Principal, DateTimeOffset CreatedAt);

    public string Store(ClaimsPrincipal principal)
    {
        var nonce = Guid.NewGuid().ToString("N");
        _cache[nonce] = new CacheEntry(principal, DateTimeOffset.UtcNow);
        return nonce;
    }

    public ClaimsPrincipal? Consume(string nonce)
    {
        if (_cache.TryRemove(nonce, out var entry))
        {
            return entry.Principal;
        }
        return null;
    }

    /// <summary>
    /// Removes expired entries. Called periodically or on demand.
    /// </summary>
    public void EvictExpired()
    {
        var cutoff = DateTimeOffset.UtcNow - EntryTtl;
        foreach (var (key, entry) in _cache)
        {
            if (entry.CreatedAt < cutoff)
            {
                _cache.TryRemove(key, out _);
            }
        }
    }
}
