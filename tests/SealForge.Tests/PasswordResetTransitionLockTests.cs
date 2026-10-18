using System.Reflection;
using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;
using SealForge.Web.Components.Pages;

namespace SealForge.Tests;

public sealed class PasswordResetTransitionLockTests
{
    [Fact]
    public async Task PasswordReset_SuccessViewRejectsTheOldSubmitWithoutConsumingAgain()
    {
        await using var context = CreateContext();
        var db = context.Services.GetRequiredService<SealForgeDbContext>();
        var realm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
        var user = new User("Reset Test", "reset@example.test", isAdmin: true);
        db.AuthRealms.Add(realm);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var identity = new UserIdentity("reset-test", realm, new PasswordHasher<User>().HashPassword(user, "Synthetic-Old-Password-123!"));
        user.AddIdentity(identity);
        db.UserIdentities.Add(identity);
        await db.SaveChangesAsync();
        var generated = await context.Services.GetRequiredService<AdminPasswordResetService>()
            .GenerateResetCodeAsync(user.Id, user.Id);
        var cut = context.Render<PasswordReset>();
        Set(cut, "resetCodeInput", generated.PlaintextCode);
        Set(cut, "newPasswordInput", "Synthetic-New-Password-123!");
        Set(cut, "confirmPasswordInput", "Synthetic-New-Password-123!");
        var oldSubmit = cut.FindComponent<MudButton>().Instance;
        await cut.InvokeAsync(() => oldSubmit.OnClick.InvokeAsync());
        Assert.Contains("Password has been successfully reset!", cut.Markup);
        var audit = (UiAuditService)context.Services.GetRequiredService<IAuditService>();
        var records = audit.AuditRecords.Count;
        await cut.InvokeAsync(() => oldSubmit.OnClick.InvokeAsync());
        Assert.Equal(records, audit.AuditRecords.Count);
        Assert.All(cut.FindComponents<MudAlert>(), alert => Assert.Equal(Severity.Success, alert.Instance.Severity));
        Assert.Contains("href=\"/login\"", cut.Markup);
    }

    [Fact]
    public async Task PasswordReset_InvalidInputLeavesTheSourceReadyToRetry()
    {
        await using var context = CreateContext();
        var cut = context.Render<PasswordReset>();
        await cut.InvokeAsync(() => cut.FindComponent<MudButton>().Instance.OnClick.InvokeAsync());
        Assert.Contains("Reset code is required.", cut.Markup);
        Assert.False(cut.FindComponent<MudButton>().Instance.Disabled);
    }

    private static void Set(IRenderedComponent<PasswordReset> cut, string name, string value)
        => typeof(PasswordReset).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(cut.Instance, value);

    private static BunitContext CreateContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddHttpContext(context, new ClaimsPrincipal(new ClaimsIdentity()));
        context.Services.AddSingleton<IAuditService>(new UiAuditService());
        context.Services.AddScoped<AdminPasswordResetService>();
        context.Services.AddSingleton<IPasswordResetRateLimiter>(new UiPasswordResetRateLimiter());
        return context;
    }
}
