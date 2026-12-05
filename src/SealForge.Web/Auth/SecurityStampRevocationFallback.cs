using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Auth;

/// <summary>
/// Durable fallback when a per-session revocation cannot be written. Rotating
/// the user's security stamp invalidates every cookie for that user, including
/// one that would otherwise be rehydrated after a Web restart.
/// </summary>
public sealed class SecurityStampRevocationFallback(SealForgeDbContext db)
{
    public async Task<bool> TryRotateAsync(
        ClaimsPrincipal? principal,
        CancellationToken cancellationToken = default)
    {
        var rawUserId = principal?.FindFirst(AuthConstants.AdminUserIdClaim)?.Value
            ?? principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(rawUserId, out var userId))
            return false;

        var user = await db.Users.SingleOrDefaultAsync(candidate => candidate.Id == userId, cancellationToken);
        if (user is null)
            return false;

        user.RotateSecurityStamp();
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
