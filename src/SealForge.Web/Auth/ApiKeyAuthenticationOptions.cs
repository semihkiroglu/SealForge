using Microsoft.AspNetCore.Authentication;

namespace SealForge.Web.Auth;

/// <summary>
/// Options for the API key authentication handler.
/// </summary>
public class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    /// <summary>
    /// The header name for API key authentication (default: Authorization).
    /// The handler checks both Authorization: Bearer &lt;key&gt; and X-Api-Key.
    /// </summary>
    public string HeaderName { get; set; } = "Authorization";
}
