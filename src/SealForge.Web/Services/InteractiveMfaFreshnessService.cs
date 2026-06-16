using System.Security.Claims;
using SealForge.Web.Auth;

namespace SealForge.Web.Services;

/// <summary>
/// Result of an MFA freshness check against a <see cref="ClaimsPrincipal"/>.
/// </summary>
public record MfaFreshnessResult(bool IsFresh, DateTimeOffset? LastVerifiedAt, TimeSpan? Elapsed);

/// <summary>
/// Checks whether the MFA verification on a <see cref="ClaimsPrincipal"/> is fresh
/// enough to satisfy the high-risk action freshness window.
/// </summary>
public class InteractiveMfaFreshnessService
{
    /// <summary>
    /// Returns <see cref="MfaFreshnessResult"/> indicating whether MFA verification
    /// on the given principal is within the
    /// <see cref="AuthConstants.HighRiskActionMfaFreshnessWindow"/> (5 minutes).
    /// A principal without the MFA verification claim is considered stale.
    /// </summary>
    public MfaFreshnessResult CheckFreshness(ClaimsPrincipal principal)
    {
        if (principal == null)
            return new MfaFreshnessResult(false, null, null);

        var mfaVerifiedAtStr = principal.FindFirst(AuthConstants.MfaVerifiedAtClaim)?.Value;
        if (string.IsNullOrEmpty(mfaVerifiedAtStr))
            return new MfaFreshnessResult(false, null, null);

        if (!DateTimeOffset.TryParse(mfaVerifiedAtStr, out var mfaVerifiedAt))
            return new MfaFreshnessResult(false, null, null);

        var now = DateTimeOffset.UtcNow;
        var elapsed = now - mfaVerifiedAt;

        return new MfaFreshnessResult(
            elapsed <= AuthConstants.HighRiskActionMfaFreshnessWindow,
            mfaVerifiedAt,
            elapsed);
    }
}
