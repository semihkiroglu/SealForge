using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Web.Auth;
using SealForge.Web.Services;
using UsersPage = SealForge.Web.Components.Pages.Admin.Users.Index;

namespace SealForge.Tests;

public sealed class UiHeaderAndCreateFormTests
{
    [Fact]
    public async Task UsersCreateForm_ForLdapRealm_HidesLocalPasswordAndRequiresDirectoryIdentity()
    {
        await using var context = CreateUsersContext(seed: db =>
        {
            var ldapRealm = new AuthRealm("corp", "Corp Directory", isBuiltIn: false);
            ldapRealm.ConfigureLdap("ldap.corp.test", 636, "dc=corp,dc=test",
                "cn=svc,dc=corp,dc=test", "secret", "(uid={0})");
            db.AuthRealms.Add(ldapRealm);
        });
        var cut = context.Render<UsersPage>();
        cut.WaitForAssertion(() => Assert.Contains("No users found.", cut.Markup));

        await cut.Find("[data-testid='users-create-open']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Created in the Local realm", cut.Markup));

        var realmSelect = cut.FindComponents<MudSelect<string>>()
            .Single(select => select.Instance.Label == "Authentication Realm");
        await cut.InvokeAsync(() => realmSelect.Instance.ValueChanged.InvokeAsync("corp"));

        cut.WaitForAssertion(() => Assert.Contains("Look up in directory", cut.Markup));
        Assert.Contains("never stored by SealForge", cut.Markup);
        Assert.DoesNotContain("Initial Password", cut.Markup);
        Assert.DoesNotContain("Created in the Local realm", cut.Markup);

        var dnField = cut.FindComponents<MudTextField<string>>()
            .Single(field => field.Instance.Label == "Distinguished Name");
        Assert.Contains("blocks sign-in", dnField.Instance.HelperText, StringComparison.Ordinal);
    }

    private static BunitContext CreateUsersContext(Action<SealForge.Infrastructure.Persistence.SealForgeDbContext>? seed = null)
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        if (seed is not null)
        {
            using var db = new SealForge.Infrastructure.Persistence.SealForgeDbContext(options);
            seed(db);
            db.SaveChanges();
        }
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity("Test")));
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<IUserManagementService>(new UiUserManagementService()));
        context.Services.Add(ServiceDescriptor.Scoped<AdminPasswordResetService, AdminPasswordResetService>());
        context.Services.Add(ServiceDescriptor.Singleton<IPasswordResetRateLimiter>(new UiPasswordResetRateLimiter()));
        return context;
    }
}
