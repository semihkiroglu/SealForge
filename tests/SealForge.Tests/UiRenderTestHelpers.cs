using Bunit;
using Bunit.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using SealForge.Application.Interfaces;
using SealForge.Web.Auth;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;
using System.Security.Claims;

namespace SealForge.Tests;

internal static class UiRenderTestHelpers
{
    public static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.Services.AddMudServices();
        var pollingTimers = new ManualPagePollingTimerFactory();
        context.Services.AddSingleton<IPagePollingTimerFactory>(pollingTimers);
        context.Services.AddSingleton(pollingTimers);
        context.Services.AddSingleton<ILdapDirectoryService>(new UiLdapDirectoryService());
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        return context;
    }

    public static DbContextOptions<SealForgeDbContext> AddDatabase(BunitContext context)
    {
        var options = new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase($"ui-render-{Guid.NewGuid():N}")
            .Options;
        context.Services.Add(ServiceDescriptor.Scoped<SealForgeDbContext>(_ => new SealForgeDbContext(options)));
        return options;
    }

    public static void AddConfiguration(BunitContext context, string? maxUploadSize = null)
    {
        var values = new Dictionary<string, string?>();
        if (maxUploadSize is not null)
            values["SEALFORGE_MAX_UPLOAD_SIZE"] = maxUploadSize;
        context.Services.Add(ServiceDescriptor.Singleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build()));
    }

    public static void AddHttpContext(BunitContext context, ClaimsPrincipal user)
    {
        var httpContext = new DefaultHttpContext { User = user };
        context.Services.Add(ServiceDescriptor.Singleton<IHttpContextAccessor>(new HttpContextAccessor
        {
            HttpContext = httpContext
        }));
    }

    public static BunitAuthorizationContext SetUser(
        BunitContext context,
        bool isAdmin = false,
        bool authenticated = true,
        Guid? userId = null)
    {
        var authorization = context.AddAuthorization();
        if (!authenticated)
        {
            authorization.SetNotAuthorized();
            return authorization;
        }

        authorization.SetAuthorized(isAdmin ? "Admin User" : "Interactive User");
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, (userId ?? Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")).ToString()),
            new(ClaimTypes.Name, isAdmin ? "Admin User" : "Interactive User")
        };
        if (isAdmin)
            claims.Add(new Claim(AuthConstants.AdminRoleClaim, AuthConstants.AdminRoleValue));
        authorization.SetClaims(claims.ToArray());
        authorization.SetPolicies(isAdmin
            ? new[] { AuthConstants.InteractiveUserPolicy, AuthConstants.InteractiveAdminPolicy }
            : new[] { AuthConstants.InteractiveUserPolicy });
        authorization.SetClaims(claims.ToArray());
        return authorization;
    }
}
