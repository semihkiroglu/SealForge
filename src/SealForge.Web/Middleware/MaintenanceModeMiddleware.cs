using SealForge.Infrastructure.Services;

namespace SealForge.Web.Middleware;

/// <summary>
/// Returns HTTP 503 while an exclusive maintenance operation is active.
/// The restore itself runs on an existing Blazor circuit; new HTTP requests are
/// rejected so API consumers cannot mutate state during pg_restore.
/// </summary>
public sealed class MaintenanceModeMiddleware
{
    private readonly RequestDelegate _next;

    public MaintenanceModeMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, MaintenanceModeService maintenanceMode)
    {
        if (maintenanceMode.IsEnabled)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.ContentType = "text/plain; charset=utf-8";
            await context.Response.WriteAsync(
                $"SealForge is temporarily unavailable for maintenance: {maintenanceMode.Reason}");
            return;
        }

        await _next(context);
    }
}
