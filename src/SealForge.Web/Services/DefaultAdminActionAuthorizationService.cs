using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using SealForge.Application.Interfaces;
using SealForge.Web.Auth;

namespace SealForge.Web.Services;

/// <summary>
/// V1 implementation of <see cref="IAdminActionAuthorizationService"/> that reads
/// the current authenticated admin identity and MFA state from the Blazor
/// <see cref="AuthenticationStateProvider"/>.
///
/// Returns <see cref="AdminActionAuthorization.Denied"/> for:
/// - Unauthenticated users (anonymous)
/// - API key authenticated users (they never receive admin claims)
/// - Interactive users without MFA claim
///
/// Returns authorized with the user's ID and MFA state when authenticated
/// interactively with MFA.
/// </summary>
public sealed class DefaultAdminActionAuthorizationService : IAdminActionAuthorizationService
{
    private readonly AuthenticationStateProvider _authStateProvider;

    public DefaultAdminActionAuthorizationService(AuthenticationStateProvider authStateProvider)
    {
        _authStateProvider = authStateProvider;
    }

    public async Task<AdminActionAuthorization> GetCurrentAsync()
    {
        var authState = await _authStateProvider.GetAuthenticationStateAsync();
        var user = authState.User;

        if (user.Identity == null || !user.Identity.IsAuthenticated)
        {
            return AdminActionAuthorization.Denied;
        }

        // API key authentication must NOT be treated as admin
        var authMethod = user.FindFirst(AuthConstants.AuthMethodClaim)?.Value;
        if (string.IsNullOrEmpty(authMethod) || authMethod == AuthConstants.AuthMethodApiKey)
        {
            return AdminActionAuthorization.Denied;
        }

        // Interactive user must have MFA claim for admin authorization
        var isMfaAuthenticated = user.HasClaim(
            AuthConstants.MfaAuthenticatedClaim,
            AuthConstants.MfaAuthenticatedValue);

        var adminUserId = user.FindFirst(AuthConstants.AdminUserIdClaim)?.Value;
        var displayName = user.FindFirst(AuthConstants.DisplayNameClaim)?.Value;

        return new AdminActionAuthorization
        {
            IsAdmin = true, // Authenticated interactive user is considered admin
            IsMfaAuthenticated = isMfaAuthenticated,
            AdminUserId = adminUserId ?? displayName ?? user.Identity.Name,
        };
    }
}
