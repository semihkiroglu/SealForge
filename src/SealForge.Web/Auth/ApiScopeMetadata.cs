using Microsoft.AspNetCore.Builder;

namespace SealForge.Web.Auth;

/// <summary>
/// Scope names used by the V1 API endpoints.
/// </summary>
public static class ApiScopes
{
    public const string Submit = "submit";
    public const string Status = "status";
    public const string Download = "download";
    public const string Health = "health:read";
}

/// <summary>
/// Endpoint metadata declaring the API scope required for the endpoint.
/// </summary>
public sealed record ApiScopeMetadata(string Scope);

/// <summary>
/// Endpoint convention helpers for declaring API scope requirements.
/// </summary>
public static class ApiScopeEndpointConventionExtensions
{
    public static TBuilder RequireApiScope<TBuilder>(this TBuilder builder, string scope)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        builder.WithMetadata(new ApiScopeMetadata(scope));
        return builder;
    }
}
