using Bunit;
using Bunit.TestDoubles;
using MudBlazor.Services;
using SealForge.Web.Auth;

namespace SealForge.Tests;

internal static class UiRenderTestHelpers
{
    public static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.Services.AddMudServices();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        return context;
    }

    public static BunitAuthorizationContext SetUser(
        BunitContext context,
        bool isAdmin = false,
        bool authenticated = true)
    {
        var authorization = context.AddAuthorization();
        if (!authenticated)
        {
            authorization.SetNotAuthorized();
            return authorization;
        }

        authorization.SetAuthorized(isAdmin ? "Admin User" : "Interactive User");
        authorization.SetPolicies(isAdmin
            ? new[] { AuthConstants.InteractiveUserPolicy, AuthConstants.InteractiveAdminPolicy }
            : new[] { AuthConstants.InteractiveUserPolicy });
        return authorization;
    }
}
