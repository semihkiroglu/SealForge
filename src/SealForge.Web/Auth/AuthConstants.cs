namespace SealForge.Web.Auth;

/// <summary>
/// Authentication scheme and policy constants for SealForge V1.
/// </summary>
public static class AuthConstants
{
    /// <summary>Scheme name for API key authentication.</summary>
    public const string ApiKeyScheme = "ApiKey";

    /// <summary>Scheme name for interactive cookie authentication.</summary>
    public const string InteractiveScheme = "InteractiveCookie";

    /// <summary>Policy name for API client access (non-admin endpoints only).</summary>
    public const string ApiClientPolicy = "ApiClient";

    /// <summary>
    /// Policy name for interactive admin access. Requires an MFA-authenticated
    /// interactive session with admin privileges.
    /// </summary>
    public const string InteractiveAdminPolicy = "InteractiveAdmin";

    /// <summary>Claim type for the admin user ID.</summary>
    public const string AdminUserIdClaim = "sealforge:admin_user_id";

    /// <summary>Claim type for MFA authentication status.</summary>
    public const string MfaAuthenticatedClaim = "sealforge:mfa_authenticated";

    /// <summary>Claim value indicating MFA is authenticated.</summary>
    public const string MfaAuthenticatedValue = "true";

    /// <summary>Claim type for the user display name.</summary>
    public const string DisplayNameClaim = "sealforge:display_name";

    /// <summary>Claim type indicating the authentication method (apikey or interactive).</summary>
    public const string AuthMethodClaim = "sealforge:auth_method";

    /// <summary>Claim value for API key authentication method.</summary>
    public const string AuthMethodApiKey = "apikey";

    /// <summary>Claim value for interactive authentication method.</summary>
    public const string AuthMethodInteractive = "interactive";

    /// <summary>Claim type for admin role (sealforge:admin).</summary>
    public const string AdminRoleClaim = "sealforge:admin";

    /// <summary>Claim value indicating user is an admin.</summary>
    public const string AdminRoleValue = "true";

    /// <summary>Default session duration for interactive cookies (15 minutes).</summary>
    public static readonly TimeSpan SessionDuration = TimeSpan.FromMinutes(15);
}
