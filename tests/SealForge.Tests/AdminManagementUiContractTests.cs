using Bunit;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Interfaces;
using SealForge.Web.Auth;
using UsersPage = SealForge.Web.Components.Pages.Admin.Users.Index;
using AssignmentsPage = SealForge.Web.Components.Pages.Admin.SigningAssignments.Index;

namespace SealForge.Tests;

public sealed class AdminManagementUiContractTests
{
    [Fact]
    public void Program_RegistersAdminManagementServices()
    {
        var content = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "SealForge.Web", "Program.cs"));

        Assert.Contains("AddScoped<IUserManagementService, AdminUserManagementService>", content);
        Assert.Contains("AddScoped<ISigningAssignmentManagementService, AdminSigningAssignmentManagementService>", content);
        Assert.Contains("AddMemoryCache", content);
        Assert.Contains("AddSingleton<MfaReVerificationTicketStore>", content);
        Assert.Contains("ticketStore.MarkVerified(refreshedPrincipal, verifiedAt)", content);
        Assert.Contains("ticketStore.Remove(httpContext.User)", content);

        foreach (var pageName in new[] { "Users", "ApiClients", "SigningAssignments", "Tokens" })
        {
            var page = ReadAdminPage(pageName);
            Assert.Contains("@inject IAdminActionAuthorizationService AdminAuth", page);
            Assert.Contains("<MfaReVerificationModal", page);
        }
    }

    [Fact]
    public async Task UsersPage_UsesManagementServiceForEnableAndRoleMutations()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity("Test")));
        var adminAuth = new UiAdminAuthorizationService();
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(adminAuth));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<IUserManagementService>(new UiUserManagementService()));
        context.Services.Add(ServiceDescriptor.Describe(
            typeof(AdminPasswordResetService),
            typeof(AdminPasswordResetService),
            ServiceLifetime.Scoped));
        context.Services.Add(ServiceDescriptor.Singleton<IPasswordResetRateLimiter>(new UiPasswordResetRateLimiter()));

        var cut = context.Render<UsersPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='users-create-open']")));
        var createButton = cut.Find("[data-testid='users-create-open']");
        Assert.Equal("Create", createButton.TextContent.Trim());
        await createButton.ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Created in the Local realm", cut.Markup));

        Assert.Contains("mud-overlay", cut.Markup);
        Assert.DoesNotContain("CreateRealmIsLdap", cut.Markup);
        Assert.Contains("Initial Password", cut.Markup);
        Assert.Contains("Administrator role", cut.Markup);
        Assert.Contains("MFA enrollment is required on first login", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SigningAssignmentsPage_ProvidesCreateAndUpdateManagementFlow()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        var adminAuth = new UiAdminAuthorizationService
        {
            Current = new AdminActionAuthorization
            {
                IsAdmin = true,
                IsMfaAuthenticated = true,
                IsMfaFresh = false,
                AdminUserId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
            }
        };
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(adminAuth));
        context.Services.Add(ServiceDescriptor.Singleton<ISigningAssignmentManagementService>(
            new UiSigningAssignmentManagementService()));

        var cut = context.Render<AssignmentsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='signing-permission-add']")));
        Assert.Equal("Create", cut.Find("[data-testid='signing-permission-add']").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid='signing-permission-dialog']"));
        await cut.Find("[data-testid='signing-permission-add']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='signing-permission-dialog']")));
        Assert.Contains("User", cut.Markup);
        Assert.Contains("API Client", cut.Markup);

        await cut.Find("[data-testid='signing-permission-save']")
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Fresh MFA verification required", cut.Markup));
    }

    private static string ReadAdminPage(string pageName) => File.ReadAllText(Path.Combine(
        FindRepoRoot(),
        "src",
        "SealForge.Web",
        "Components",
        "Pages",
        "Admin",
        pageName,
        "Index.razor"));

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SealForge.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
