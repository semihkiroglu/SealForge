using Microsoft.EntityFrameworkCore;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;

namespace SealForge.Web.Middleware;

/// <summary>
/// Redirects all HTTP requests to <c>/setup</c> when Initial Setup is required,
/// and redirects <c>/setup</c> away when setup is already complete.
///
/// Blazor Server interactive circuits (SignalR) bypass middleware after the
/// initial handshake, so individual pages (Login, Home, etc.) also perform
/// their own setup-status check in <c>OnInitializedAsync</c>.
///
/// Redirect is <b>skipped in non-Production environments</b> so that integration
/// tests and local development work without seeding setup-complete data.
/// </summary>
public sealed class SetupRedirectMiddleware
{
    private static readonly PathString SetupPath = "/setup";
    private static readonly PathString LoginPath = "/login";

    /// <summary>
    /// Path prefixes that are always allowed regardless of setup status.
    /// </summary>
    private static readonly PathString[] AllowList =
    [
        "/setup",
        "/_blazor",       // Blazor Server SignalR hub
        "/_framework",    // Blazor JS resources
        "/_content",      // Static assets (MudBlazor, etc.)
        "/css",
        "/js",
        "/favicon",
        "/swagger",
        "/health",        // Health check endpoint
        "/auth",          // Auth endpoints (signin, signout, mfa-complete)
        "/Error",
        "/access-denied",
    ];

    private readonly RequestDelegate _next;
    private readonly IWebHostEnvironment _env;

    public SetupRedirectMiddleware(RequestDelegate next, IWebHostEnvironment env)
    {
        _next = next;
        _env = env;
    }

    public async Task InvokeAsync(HttpContext context, SealForgeDbContext db)
    {
        // Skip redirect logic in non-production environments (dev, tests).
        // WebApplicationFactory defaults to "Development", and integration
        // tests don't need to seed setup-complete state just to avoid redirects.
        if (!_env.IsProduction())
        {
            await _next(context);
            return;
        }

        var path = context.Request.Path;

        // Pass through allow-listed paths immediately
        if (IsAllowed(path))
        {
            await _next(context);
            return;
        }

        // Pass through API requests — API clients can't complete setup.
        if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        // Check setup status
        var requiresSetup = await InitialSetupService.IsSetupRequiredAsync(db);

        if (requiresSetup)
        {
            // Setup is required → redirect everything else to /setup
            context.Response.Redirect("/setup");
            return;
        }

        // Setup is complete → redirect /setup to /login
        if (path == SetupPath)
        {
            context.Response.Redirect(LoginPath);
            return;
        }

        await _next(context);
    }

    private static bool IsAllowed(PathString path)
    {
        foreach (var prefix in AllowList)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
