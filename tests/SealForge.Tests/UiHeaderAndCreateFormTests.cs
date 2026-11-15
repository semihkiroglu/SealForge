using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Web.Auth;
using SealForge.Web.Services;
using ApiClientsPage = SealForge.Web.Components.Pages.Admin.ApiClients.Index;
using SigningAssignmentsPage = SealForge.Web.Components.Pages.Admin.SigningAssignments.Index;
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

        await HeaderCreateButton(cut, "users-create-open").ClickAsync(new MouseEventArgs());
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

    [Fact]
    public async Task UsersCreateForm_IsSingleColumn_WithMfaNoticeFirst()
    {
        await using var context = CreateUsersContext();
        var cut = context.Render<UsersPage>();
        cut.WaitForAssertion(() => Assert.Contains("No users found.", cut.Markup));

        await HeaderCreateButton(cut, "users-create-open").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Created in the Local realm", cut.Markup));

        var dialog = cut.Find(".sf-dialog-card");
        var firstItem = dialog.QuerySelector(".mud-grid > .mud-grid-item");
        Assert.NotNull(firstItem);
        Assert.Contains("Created in the Local realm", firstItem.TextContent, StringComparison.Ordinal);

        AssertSingleColumnRows(dialog, expectedCount: 6);

        var password = cut.FindComponents<MudTextField<string>>()
            .Single(field => field.Instance.Label == "Initial Password");
        await cut.InvokeAsync(() => password.Instance.ValueChanged.InvokeAsync("Strong-Pass-12345"));
        cut.WaitForAssertion(() => Assert.Contains("Confirm Password", cut.Find(".sf-dialog-card").TextContent));

        AssertSingleColumnRows(cut.Find(".sf-dialog-card"), expectedCount: 7);
    }

    [Fact]
    public async Task PageHeaderCreateActions_UseResourceNamedContext()
    {
        await using (var context = CreateUsersContext())
        {
            var cut = context.Render<UsersPage>();
            cut.WaitForAssertion(() => Assert.Contains("No users found.", cut.Markup));
            Assert.Equal("Create", HeaderCreateButton(cut, "users-create-open").TextContent.Trim());
            Assert.DoesNotContain("Create User", cut.Markup);
        }

        await using (var context = CreateApiClientsContext())
        {
            var cut = context.Render<ApiClientsPage>();
            cut.WaitForAssertion(() => Assert.Contains("No API clients configured", cut.Markup));
            Assert.Equal("Create", HeaderCreateButton(cut, "api-clients-create-open").TextContent.Trim());
            Assert.DoesNotContain("Create API Client", cut.Markup);
        }

        await using (var context = CreateSigningAssignmentsContext())
        {
            var cut = context.Render<SigningAssignmentsPage>();
            cut.WaitForAssertion(() => Assert.Contains("No signing permissions configured", cut.Markup));
            Assert.Equal("Create", HeaderCreateButton(cut, "signing-permission-add").TextContent.Trim());
            Assert.DoesNotContain("Add Permission", cut.Markup);
        }
    }

    [Fact]
    public async Task ApiClientCreateDialog_KeepsNoScopesNote_AndDropsRedundantCaptions()
    {
        await using var context = CreateApiClientsContext();
        var cut = context.Render<ApiClientsPage>();
        cut.WaitForAssertion(() => Assert.Contains("No API clients configured", cut.Markup));

        await HeaderCreateButton(cut, "api-clients-create-open").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Create API Client", cut.Markup));

        var dialog = cut.Find(".sf-dialog-card");
        Assert.Contains("Expiry (optional)", dialog.TextContent);
        Assert.Contains("IP Allowlist (semicolon-separated, optional)", dialog.TextContent);
        Assert.Contains("No scopes selected — the key cannot access any API endpoints.", dialog.TextContent);
        Assert.DoesNotContain("Leave empty for no expiry.", dialog.TextContent);
        Assert.DoesNotContain("Leave empty to allow all IPs.", dialog.TextContent);
    }

    [Fact]
    public async Task EmptyStateGuidance_MatchesCreateActionLabels()
    {
        await using (var context = CreateApiClientsContext())
        {
            var cut = context.Render<ApiClientsPage>();
            cut.WaitForAssertion(() => Assert.Contains("No API clients configured", cut.Markup));
            Assert.Contains("No API clients configured. Click \"Create\" to add one.", cut.Markup);
            Assert.DoesNotContain("Click \"Create API Client\"", cut.Markup);
        }

        await using (var context = CreateSigningAssignmentsContext())
        {
            var cut = context.Render<SigningAssignmentsPage>();
            cut.WaitForAssertion(() => Assert.Contains("No signing permissions configured", cut.Markup));
            Assert.Contains("No signing permissions configured. Click \"Create\" to grant one.", cut.Markup);
            Assert.DoesNotContain("Click \"Add Permission\"", cut.Markup);
        }
    }

    private static AngleSharp.Dom.IElement HeaderCreateButton<TComponent>(
        IRenderedComponent<TComponent> cut,
        string testId) where TComponent : Microsoft.AspNetCore.Components.IComponent
        => cut.Find($"[data-testid='{testId}']");

    private static void AssertSingleColumnRows(AngleSharp.Dom.IElement dialog, int expectedCount)
    {
        var items = dialog.QuerySelectorAll(".mud-grid > .mud-grid-item");
        Assert.Equal(expectedCount, items.Length);
        foreach (var item in items)
        {
            Assert.Contains("mud-grid-item-xs-12", item.ClassList);
            Assert.DoesNotContain(item.ClassList, className =>
                className.StartsWith("mud-grid-item-sm-", StringComparison.Ordinal) ||
                className.StartsWith("mud-grid-item-md-", StringComparison.Ordinal) ||
                className.StartsWith("mud-grid-item-lg-", StringComparison.Ordinal) ||
                className.StartsWith("mud-grid-item-xl-", StringComparison.Ordinal));
        }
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

    private static BunitContext CreateApiClientsContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<IApiKeyCredentialService>(new UnusedApiKeyCredentialService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(new StubSessionAuthorizationGuard()));
        context.Services.Add(ServiceDescriptor.Scoped<AdminApiClientService, AdminApiClientService>());
        return context;
    }

    private static BunitContext CreateSigningAssignmentsContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISigningAssignmentManagementService>(
            new UiSigningAssignmentManagementService()));
        return context;
    }

    private sealed class UnusedApiKeyCredentialService : IApiKeyCredentialService
    {
        public ApiKeyCredentialResult CreateKey(string name, string? scopes = null)
            => throw new NotSupportedException();

        public ApiKeyCredentialResult RotateKey(ApiClient client)
            => throw new NotSupportedException();
    }
}
