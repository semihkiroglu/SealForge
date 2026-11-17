using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Security;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;
using SealForge.Web.Components.Pages.Admin;
using SealForge.Web.Services;
using ClientsPage = SealForge.Web.Components.Pages.Admin.ApiClients.Index;
using RealmsPage = SealForge.Web.Components.Pages.Admin.LdapRealms.Index;
using UsersPage = SealForge.Web.Components.Pages.Admin.Users.Index;
using HealthDialog = SealForge.Web.Components.Pages.Admin.Health.HealthCardDetailsDialog;
using JobDialog = SealForge.Web.Components.Pages.Admin.Jobs.SigningJobDetailsDialog;
using TokensPage = SealForge.Web.Components.Pages.Admin.Tokens.Index;

namespace SealForge.Tests;

public sealed class ModalLayoutTests
{
    [Theory]
    [InlineData("Users", "users-create-open", "Create User")]
    [InlineData("Clients", "api-clients-create-open", "Create Client")]
    [InlineData("Realms", "ldap-realm-add", "Add LDAP Realm")]
    public async Task CreateDialogs_SeparateHeaderBodyAndFooter_AndUseShortDecisions(
        string page, string openTestId, string title)
    {
        await using var context = CreateAdminContext();
        var cut = page switch
        {
            "Users" => (IRenderedComponent<Microsoft.AspNetCore.Components.IComponent>)context.Render<UsersPage>(),
            "Clients" => context.Render<ClientsPage>(),
            "Realms" => context.Render<RealmsPage>(),
            _ => throw new ArgumentOutOfRangeException(nameof(page))
        };
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($"[data-testid='{openTestId}']")));
        await cut.Find($"[data-testid='{openTestId}']").ClickAsync(new MouseEventArgs());

        var modal = cut.Find(".sf-modal");
        AssertSections(modal, title);
        var decisions = modal.QuerySelectorAll(".sf-modal__primary-actions button");
        Assert.Equal(new[] { "Cancel", "Create" }, decisions.Select(button => button.TextContent.Trim()));
        Assert.Empty(modal.QuerySelectorAll(".sf-modal__body .sf-modal__footer"));
        await decisions[0].ClickAsync(new MouseEventArgs());
        Assert.Empty(cut.FindAll(".sf-modal"));
    }

    [Fact]
    public async Task RealmTestAction_IsOnTheLeft_SeparateFromCancelAndCreate()
    {
        await using var context = CreateAdminContext();
        var cut = context.Render<RealmsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='ldap-realm-add']")));
        await cut.Find("[data-testid='ldap-realm-add']").ClickAsync(new MouseEventArgs());

        var footer = cut.Find(".sf-modal__footer");
        Assert.Equal("Test", footer.QuerySelector(".sf-modal__secondary-actions button")!.TextContent.Trim());
        Assert.Equal(new[] { "Cancel", "Create" },
            footer.QuerySelectorAll(".sf-modal__primary-actions button").Select(button => button.TextContent.Trim()));
    }

    [Fact]
    public async Task MfaDialog_UsesTheSameSections_WithoutChangingVerificationOrCancellation()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        var cancelled = 0;
        var cut = context.Render<MfaReVerificationModal>(parameters => parameters
            .Add(component => component.Visible, true)
            .Add(component => component.OnCancelled, () => cancelled++));

        AssertSections(cut.Find(".sf-modal"), "Fresh MFA verification required");
        var decisions = cut.FindAll(".sf-modal__primary-actions button");
        Assert.Equal(new[] { "Cancel", "Verify" }, decisions.Select(button => button.TextContent.Trim()));
        Assert.True(decisions[1].HasAttribute("disabled"));
        await decisions[0].ClickAsync(new MouseEventArgs());
        Assert.Equal(1, cancelled);
        Assert.Empty(cut.FindAll(".sf-modal"));
    }

    [Fact]
    public async Task UserDetails_KeepOnlyTheActiveTabsActionsInTheFooter()
    {
        await using var context = CreateAdminContext();
        using (var scope = context.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var user = new User("Modal User");
            var realm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
            user.AddIdentity(new UserIdentity("modal-user", realm, "test-hash"));
            var mfa = new MfaState(user.Id);
            mfa.MarkEnrolled("test-encrypted-data");
            db.AddRange(user, realm, mfa);
            db.SaveChanges();
        }
        var cut = context.Render<UsersPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='users-details']")));
        await cut.Find("[data-testid='users-details']").ClickAsync(new MouseEventArgs());
        AssertSections(cut.Find(".sf-modal"), "User Details");
        Assert.Equal(new[] { "Disable User", "Make Admin", "Reset Password" }, SecondaryLabels(cut));
        Assert.Equal("Close", cut.Find(".sf-modal__primary-actions button").TextContent.Trim());
        Assert.Empty(cut.FindAll(".sf-modal__body .sf-detail-actions"));

        await cut.FindAll(".mud-tab").Single(tab => tab.TextContent.Contains("MFA Management", StringComparison.Ordinal))
            .ClickAsync(new MouseEventArgs());
        Assert.Equal(new[] { "Reset MFA", "Reset Codes" }, SecondaryLabels(cut));
        Assert.Empty(cut.FindAll("[data-testid='user-generate-reset-code']"));

        await cut.FindAll(".mud-tab").Last().ClickAsync(new MouseEventArgs());
        Assert.Equal(new[] { "Create Client", "Add Permission" }, SecondaryLabels(cut));
        await cut.Find(".sf-modal__primary-actions button").ClickAsync(new MouseEventArgs());
        Assert.Empty(cut.FindAll(".sf-modal"));
        await cut.Find("[data-testid='users-details']").ClickAsync(new MouseEventArgs());
        Assert.Equal(new[] { "Disable User", "Make Admin", "Reset Password" }, SecondaryLabels(cut));
    }

    [Fact]
    public async Task ClientDetails_KeepOwnerSaveNextToTheField_AndRecordActionsInTheFooter()
    {
        await using var context = CreateAdminContext();
        using (var scope = context.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            db.ApiClients.Add(new ApiClient("Modal Client", "test-prefix", "test-hash", "submit"));
            db.SaveChanges();
        }
        var cut = context.Render<ClientsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='api-client-details']")));
        await cut.Find("[data-testid='api-client-details']").ClickAsync(new MouseEventArgs());
        AssertSections(cut.Find(".sf-modal"), "Client");
        Assert.Equal(new[] { "Add Permission", "Disable", "Rotate Key" }, SecondaryLabels(cut));
        Assert.Equal(new[] { "Close" }, cut.FindAll(".sf-modal__primary-actions button")
            .Select(button => button.TextContent.Trim()));
        await cut.FindAll(".mud-tab")
            .Single(tab => tab.TextContent.Contains("Settings", StringComparison.Ordinal))
            .ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll(".sf-modal__body button[data-testid='api-client-owner-save']"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadOnlyServiceDialogs_HaveSeparateSlots_AndCloseFromTheFooter(bool health)
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        var provider = context.Render<MudDialogProvider>();
        var parameters = health
            ? new DialogParameters { ["Title"] = "Worker" }
            : new DialogParameters { ["Job"] = new SigningJob("modal-job", "test.exe", SealForge.Domain.Enums.ArtifactType.Exe) };
        await provider.InvokeAsync(() => context.Services.GetRequiredService<IDialogService>()
            .ShowAsync(health ? typeof(HealthDialog) : typeof(JobDialog), "Details", parameters,
                new DialogOptions { CloseButton = true }));
        var modal = provider.Find(".sf-modal");
        Assert.NotNull(modal.QuerySelector(":scope > .mud-dialog-title"));
        Assert.NotNull(modal.QuerySelector(".mud-focus-trap-child-container > .mud-dialog-content"));
        Assert.NotNull(modal.QuerySelector(".mud-focus-trap-child-container > .mud-dialog-actions .sf-modal__primary-actions"));
        await provider.Find(".sf-modal__primary-actions button").ClickAsync(new MouseEventArgs());
        Assert.Empty(provider.FindAll(".sf-modal"));
    }

    [Fact]
    public async Task ReconnectDialog_UsesTheSameSections_AndKeepsRetryAndResumeOnTheRight()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        context.AddAsset("reconnect-modal.js", label: "Components/Layout/ReconnectModal.razor.js");
        var cut = context.Render<SealForge.Web.Components.Layout.ReconnectModal>();
        AssertSections(cut.Find(".sf-modal"), "Connection status");
        Assert.NotNull(cut.Find(".sf-modal__primary-actions #components-reconnect-button"));
        Assert.NotNull(cut.Find(".sf-modal__primary-actions #components-resume-button"));
        Assert.Equal("none", cut.Find("dialog").GetAttribute("closedby"));
    }

    [Fact]
    public async Task TokenWizard_SharedFooterFollowsStepperNavigation_AndKeepsBackOnTheLeft()
    {
        await using var context = CreateAdminContext();
        var adminAuth = new UiAdminAuthorizationService();
        context.Services.AddSingleton<IAdminActionAuthorizationService>(adminAuth);
        context.Services.AddSingleton<ITokenConfigurationService>(new UiTokenConfigurationService());
        context.Services.AddSingleton<IRuntimeConfigurationService>(new UiRuntimeConfigurationService());
        var slots = new TokenSlotsResponse(
            [new TokenSlotInfo(42, "Modal token", "MODAL-SERIAL", "Test manufacturer",
                "/usr/lib/pkcs11/test.so", TokenSlotStatus.Operable,
                Certificates: [new TokenCertificateInfo(new string('A', 40), "Test certificate")])],
            [], DateTimeOffset.UtcNow, PcscDiagnosticStatus.Reachable);
        context.Services.AddSingleton(new WorkerTokenSlotsService(new HttpClient(
            new UiHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(slots)
            })) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton(new WorkerTokenStatusService(new HttpClient(
            UiHttpMessageHandler.ForStatus(UiTestData.DetectedToken())) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton(new WorkerPinSecretService(new HttpClient(
            new UiHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)))
            { BaseAddress = new Uri("http://localhost/") }, adminAuth));

        var cut = context.Render<TokensPage>();
        await cut.Find("[data-testid='tokens-add']").ClickAsync(new MouseEventArgs());
        AssertSections(cut.Find(".sf-modal"), "Add Token");
        await cut.Find("[data-testid='tokens-wizard-select']").ClickAsync(new MouseEventArgs());
        await cut.Find("[data-testid='tokens-wizard-scan-next']").ClickAsync(new MouseEventArgs());
        Assert.Equal(new[] { "Back" }, SecondaryLabels(cut));

        var stepper = cut.FindComponent<MudStepper>();
        Assert.True(stepper.Instance.ActiveIndexChanged.HasDelegate);
        await cut.InvokeAsync(() => stepper.Instance.ActiveIndexChanged.InvokeAsync(0));
        Assert.Single(cut.FindAll("[data-testid='tokens-wizard-scan-next']"));
        Assert.Empty(cut.FindAll(".sf-modal__secondary-actions button"));

        await cut.Find("[data-testid='tokens-wizard-scan-next']").ClickAsync(new MouseEventArgs());
        await cut.Find("[data-testid='tokens-wizard-pin-next']").ClickAsync(new MouseEventArgs());
        Assert.Equal(new[] { "Back" }, SecondaryLabels(cut));
        Assert.Equal(new[] { "Cancel", "Save" }, cut.FindAll(".sf-modal__primary-actions button")
            .Select(button => button.TextContent.Trim()));
        await cut.Find(".sf-modal__secondary-actions button").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='tokens-wizard-pin-next']"));
        Assert.Empty(cut.FindAll("[data-testid='tokens-wizard-save']"));
    }

    [Theory]
    [InlineData("Admin/Users/Index.razor")]
    [InlineData("Admin/ApiClients/Index.razor")]
    [InlineData("Admin/LdapRealms/Index.razor")]
    [InlineData("Admin/LoginLimit/Index.razor")]
    [InlineData("Admin/SigningAssignments/Index.razor")]
    [InlineData("Admin/Audit/Index.razor")]
    [InlineData("Admin/Tokens/Index.razor")]
    [InlineData("Admin/MfaReVerificationModal.razor")]
    [InlineData("Jobs.razor")]
    public void EveryOverlayDialog_DeclaresTheSharedLayout(string relativePath)
    {
        var source = ReadWebFile($"Components/Pages/{relativePath}");
        var overlays = Regex.Matches(source, @"<MudOverlay\b[^>]*>(.*?)</MudOverlay>", RegexOptions.Singleline);
        Assert.NotEmpty(overlays);
        foreach (Match overlay in overlays)
        {
            Assert.Matches(@"<MudPaper\b[^>]*Class=""[^""]*\bsf-modal\b", overlay.Value);
            Assert.Contains("sf-modal__header", overlay.Value);
            Assert.Contains("sf-modal__body", overlay.Value);
            Assert.Contains("sf-modal__footer", overlay.Value);
            Assert.Contains("sf-modal__primary-actions", overlay.Value);
            Assert.DoesNotContain("justify-content: flex-end", overlay.Value);
        }
    }

    [Theory]
    [InlineData("Components/Pages/Admin/Health/HealthCardDetailsDialog.razor")]
    [InlineData("Components/Pages/Admin/Jobs/SigningJobDetailsDialog.razor")]
    [InlineData("Components/Layout/SessionDialogs/IdleWarningDialog.razor")]
    [InlineData("Components/Layout/SessionDialogs/AbsoluteWarningDialog.razor")]
    public void ServiceDialogs_UseSharedHeaderAndFooter(string relativePath)
    {
        var source = ReadWebFile(relativePath);
        Assert.Matches(@"<MudDialog\b[^>]*Class=""[^""]*\bsf-modal\b", source);
        Assert.Contains("<TitleContent>", source);
        Assert.Contains("<DialogActions>", source);
        Assert.Contains("sf-modal__primary-actions", source);
    }

    [Fact]
    public void SharedStyles_SeparateSections_AndKeepDecisionsRightAligned()
    {
        var styles = ReadWebFile("wwwroot/app.css");
        Assert.Contains(".sf-modal__header", styles);
        Assert.Contains(".sf-modal__body", styles);
        Assert.Contains(".sf-modal__footer", styles);
        Assert.Matches(@"(?s)\.sf-modal__primary-actions\s*\{[^}]*margin-inline-start:\s*auto", styles);
        Assert.Matches(@"(?s)\.sf-modal__body,[^{]*\{[^}]*overflow-y:\s*auto", styles);
    }

    private static void AssertSections(IElement modal, string title)
    {
        Assert.Contains(title, modal.QuerySelector(":scope > .sf-modal__header")!.TextContent);
        Assert.NotNull(modal.QuerySelector(":scope > .sf-modal__body"));
        Assert.NotNull(modal.QuerySelector(":scope > .sf-modal__footer > .sf-modal__primary-actions"));
        Assert.All(modal.QuerySelectorAll(".sf-modal__footer button"), button =>
            Assert.NotNull(button.Closest(".sf-modal__primary-actions, .sf-modal__secondary-actions")));
    }

    private static IEnumerable<string> SecondaryLabels<TComponent>(IRenderedComponent<TComponent> cut)
        where TComponent : Microsoft.AspNetCore.Components.IComponent =>
        cut.FindAll(".sf-modal__secondary-actions button").Select(button => button.TextContent.Trim());

    private static BunitContext CreateAdminContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity("Test")));
        context.Services.AddSingleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService());
        context.Services.AddSingleton<IAuditService>(new UiAuditService());
        context.Services.AddSingleton<IUserManagementService>(new UiUserManagementService());
        context.Services.AddScoped<AdminPasswordResetService>();
        context.Services.AddSingleton<IPasswordResetRateLimiter>(new UiPasswordResetRateLimiter());
        context.Services.AddSingleton<ISessionAuthorizationGuard>(new StubSessionAuthorizationGuard());
        context.Services.AddSingleton<IApiKeyCredentialService>(new UnusedCredentialService());
        context.Services.AddScoped<AdminApiClientService>();
        context.Services.AddScoped<AdminAuthRealmService>();
        context.Services.AddSingleton<ISecretProtector>(new TestSecretProtector());
        return context;
    }

    private static string ReadWebFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SealForge.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory.FullName, "src", "SealForge.Web", relativePath));
    }

    private sealed class UnusedCredentialService : IApiKeyCredentialService
    {
        public ApiKeyCredentialResult CreateKey(string name, string? scopes = null) => throw new NotSupportedException();
        public ApiKeyCredentialResult RotateKey(ApiClient client) => throw new NotSupportedException();
    }
}
