using Microsoft.EntityFrameworkCore;
using Npgsql;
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
        "/app.js",
        "/app.css",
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

    public SetupRedirectMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, SealForgeDbContext db)
    {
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

        // Check setup status. Fail-open: when the database is unreachable the
        // setup status cannot be determined — assume setup is complete and let
        // the request continue (DatabaseUnavailableMiddleware, which runs
        // BEFORE this middleware, already redirects interactive requests to
        // /database-unavailable; this catch merely prevents a 500 for the
        // exempt paths like /login, /health, /database-unavailable).
        bool requiresSetup;
        try
        {
            requiresSetup = await InitialSetupService.IsSetupRequiredAsync(db);
        }
        catch (Exception ex) when (ex is NpgsqlException or System.Data.Common.DbException
            or InvalidOperationException)
        {
            requiresSetup = false;
        }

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
