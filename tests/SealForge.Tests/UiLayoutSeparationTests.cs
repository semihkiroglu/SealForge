#pragma warning disable CS8618

using Bunit;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Web.Auth;
using SealForge.Web.Components;
using SealForge.Web.Components.Layout;
using SealForge.Web.Components.Pages;
using SealForge.Web.Components.Shared;
using SealForge.Web.Services;
using SignPage = SealForge.Web.Components.Pages.Sign;
using ApiDocsPage = SealForge.Web.Components.Pages.ApiDocs;
using DashboardPage = SealForge.Web.Components.Pages.Dashboard;
using RequestsPage = SealForge.Web.Components.Pages.Requests;
using LoginPage = SealForge.Web.Components.Pages.Login;
using MfaReenrollPage = SealForge.Web.Components.Pages.MfaReenroll;
using SetupPage = SealForge.Web.Components.Pages.Setup;
using PasswordResetPage = SealForge.Web.Components.Pages.PasswordReset;
using AdminUsersPage = SealForge.Web.Components.Pages.Admin.Users.Index;
using AdminApiClientsPage = SealForge.Web.Components.Pages.Admin.ApiClients.Index;
using AdminAuditPage = SealForge.Web.Components.Pages.Admin.Audit.Index;
using AdminLdapRealmsPage = SealForge.Web.Components.Pages.Admin.LdapRealms.Index;
using AdminAssignmentsPage = SealForge.Web.Components.Pages.Admin.SigningAssignments.Index;
using AdminJobsPage = SealForge.Web.Components.Pages.Admin.Jobs.Index;
using AdminTokensPage = SealForge.Web.Components.Pages.Admin.Tokens.Index;

namespace SealForge.Tests;

/// <summary>
/// Tests for UI shell/layout separation (beta.2).
/// Ensures public/unauthenticated screens don't expose admin sidebar,
/// scaffold remnants are removed, and nav links are auth-aware.
/// </summary>
public class UiLayoutSeparationTests
{
    private static readonly string WebProjectDir = FindWebProjectDir();
    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindWebProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SealForge.Web");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/SealForge.Web/");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root");
    }

    private static string ReadFileFromWeb(string relativePath)
    {
        var fullPath = Path.Combine(WebProjectDir, relativePath);
        Assert.True(File.Exists(fullPath), $"Expected file not found: {fullPath}");
        return File.ReadAllText(fullPath);
    }

    // ── MainLayout ──────────────────────────────────────────

    // ── PublicLayout ────────────────────────────────────────

    // ── NavMenu ─────────────────────────────────────────────

    [Fact]
    public async Task NavMenu_HasAuthenticatedUserLinks()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context);

        var cut = context.Render<NavMenu>();

        Assert.Contains("Dashboard", cut.Markup);
        Assert.Contains("Sign", cut.Markup);
        Assert.Contains("Requests", cut.Markup);
        Assert.Contains("API Docs", cut.Markup);
    }

    [Fact]
    public async Task NavMenu_AuthenticatedLinksInsideFirstAuthorizeView()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context);
        var cut = context.Render<NavMenu>();

        Assert.Contains("Sign", cut.Markup);
        Assert.Contains("Requests", cut.Markup);
        Assert.Contains("API Docs", cut.Markup);
        Assert.DoesNotContain("/admin/", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    // Phase 2 merge: 3 individual NavMenu auth-structure tests
    // → 1 consolidated structural test

    [Fact]
    public async Task NavMenu_HasCorrectAuthStructure()
    {
        await using var unauthenticated = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(unauthenticated, authenticated: false);
        var publicCut = unauthenticated.Render<NavMenu>();
        Assert.DoesNotContain("/admin/", publicCut.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Sign", publicCut.Markup);

        await using var userContext = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(userContext);
        var userCut = userContext.Render<NavMenu>();
        Assert.Contains("Sign", userCut.Markup);
        Assert.Contains("Requests", userCut.Markup);
        Assert.Contains("API Docs", userCut.Markup);
        Assert.DoesNotContain("/admin/", userCut.Markup, StringComparison.OrdinalIgnoreCase);

        await using var adminContext = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(adminContext, isAdmin: true);
        var adminCut = adminContext.Render<NavMenu>();
        Assert.Contains("/admin/users", adminCut.Markup);
        Assert.Contains("/admin/api-clients", adminCut.Markup);
        Assert.Contains("/admin/jobs", adminCut.Markup);
    }

    [Fact]
    public async Task NavMenu_ContainsEveryAdminSurfaceFromRemovedConsole()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var cut = context.Render<NavMenu>();
        var renderedRoutes = cut.FindAll("a[href]")
            .Select(element => element.GetAttribute("href"))
            .Where(href => href is not null)
            .ToHashSet(StringComparer.Ordinal);
        var expectedRoutes = new[]
        {
            "/admin/health",
            "/admin/users",
            "/admin/api-clients",
            "/admin/signing-permissions",
            "/admin/jobs",
            "/admin/audit",
            "/admin/ldap-realms",
            "/admin/tokens",
            "/admin/backup",
            "/admin/login-limits"
        };

        foreach (var route in expectedRoutes)
            Assert.Contains(route, renderedRoutes);
    }

    [Fact]
    public async Task NavMenu_UsesConsolidatedBackupRouteWithoutDuplicateRestoreLink()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var cut = context.Render<NavMenu>();
        var backupLinks = cut.FindAll("a[href='/admin/backup']");

        Assert.Single(backupLinks);
        Assert.Empty(cut.FindAll("a[href='/admin/db-restore']"));
    }

    // NavMenu_AdminSectionNotVisibleToUnauthenticated — MERGED into NavMenu_HasCorrectAuthStructure (Phase 2)
    // NavMenu_UserLinksUnderInteractiveUserPolicy — MERGED into NavMenu_HasCorrectAuthStructure (Phase 2)

    [Fact]
    public async Task SignPage_ProvidesInteractiveUploadAndKeepsApiDocumentation()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddConfiguration(context, "32m");
        context.Services.Add(ServiceDescriptor.Singleton<IArtifactStorage>(new UiArtifactStorage()));
        context.Services.Add(ServiceDescriptor.Singleton<IArtifactTypeDetector>(new UiArtifactTypeDetector()));
        context.Services.Add(ServiceDescriptor.Singleton<ITlsCertificateMetadataService>(new UiTlsCertificateMetadataService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ILogger<Sign>>(NullLogger<Sign>.Instance));
        context.Services.Add(ServiceDescriptor.Singleton<ISigningPermissionAuthorizationService>(
            new UiSigningPermissionAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(new StubSessionAuthorizationGuard()));

        var cut = context.Render<SignPage>();
        cut.WaitForAssertion(() => Assert.Contains("Upload", cut.Markup));
        Assert.Empty(cut.FindAll("input[type='file']"));
        Assert.Contains("/api-docs", cut.Markup);
        await cut.Find("[data-testid='signing-request-new']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[type='file']")));
    }

    // ── Public pages use PublicLayout ───────────────────────

    [Theory]
    [InlineData("Login.razor")]
    [InlineData("Setup.razor")]
    [InlineData("AccessDenied.razor")]
    [InlineData("Error.razor")]
    [InlineData("MfaReenroll.razor")]
    [InlineData("Home.razor")]
    [InlineData("PasswordReset.razor")]
    public void PublicPage_UsesPublicLayout(string pageFile)
    {
        var path = $"Components/Pages/{pageFile}";
        var fullPath = Path.Combine(WebProjectDir, path.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Expected file not found: {fullPath}");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("@layout PublicLayout", content);
    }

    // ── Admin pages still use default MainLayout ────────────

    [Theory]
    [InlineData("Admin/Users/Index.razor")]
    [InlineData("Admin/ApiClients/Index.razor")]
    [InlineData("Admin/Audit/Index.razor")]
    [InlineData("Admin/LdapRealms/Index.razor")]
    [InlineData("Admin/SigningAssignments/Index.razor")]
    [InlineData("Admin/Jobs/Index.razor")]
    [InlineData("Admin/Tokens/Index.razor")]
    public void AdminPage_DoesNotOverrideLayout(string relativePath)
    {
        var pageType = relativePath switch
        {
            "Admin/Users/Index.razor" => typeof(AdminUsersPage),
            "Admin/ApiClients/Index.razor" => typeof(AdminApiClientsPage),
            "Admin/Audit/Index.razor" => typeof(AdminAuditPage),
            "Admin/LdapRealms/Index.razor" => typeof(AdminLdapRealmsPage),
            "Admin/SigningAssignments/Index.razor" => typeof(AdminAssignmentsPage),
            "Admin/Jobs/Index.razor" => typeof(AdminJobsPage),
            "Admin/Tokens/Index.razor" => typeof(AdminTokensPage),
            _ => throw new ArgumentOutOfRangeException(nameof(relativePath), relativePath, null)
        };

        var hasExplicitLayout = pageType
            .GetCustomAttributes(inherit: true)
            .OfType<LayoutAttribute>()
            .Any();
        Assert.False(hasExplicitLayout, $"{relativePath} should inherit MainLayout from Routes.razor");
    }

    // LegacyTokenReviewRoute_IsRemoved — DELETED (archaeology, Phase 1 cleanup)

    // ── Routes.razor default layout is MainLayout ───────────

    [Fact]
    public void Routes_DefaultLayoutIsMainLayout()
    {
        var content = ReadFileFromWeb("Components/Routes.razor");
        Assert.Contains("MainLayout", content);
    }

    // ── Home page is redirect-only ──────────────────────────

    [Fact]
    public void HomePage_IsRedirectOnly()
    {
        var path = Path.Combine(WebProjectDir, "Components", "Pages", "Home.razor");
        Assert.True(File.Exists(path), "Home.razor not found");
        var content = File.ReadAllText(path);

        // Home should contain redirect logic to /setup, /login, /dashboard
        Assert.Contains("NavigateTo(\"/setup\"", content);
        Assert.Contains("NavigateTo(\"/login\"", content);
        Assert.Contains("NavigateTo(\"/dashboard\"", content);
        Assert.Contains("Loading SealForge...", content);
    }

    // ── Dashboard page ──────────────────────────────────────

    [Fact]
    public async Task DashboardPage_UsesInteractiveUserPolicy()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context);
        UiRenderTestHelpers.AddDatabase(context);
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenStatusService(new HttpClient(
            UiHttpMessageHandler.ForStatus(HardwareTokenStatusResponse.Unavailable("Worker unavailable.")))
        {
            BaseAddress = new Uri("http://localhost/")
        })));
        context.Services.Add(ServiceDescriptor.Singleton<ILogger<DashboardPage>>(NullLogger<DashboardPage>.Instance));

        var cut = context.Render<DashboardPage>();
        cut.WaitForAssertion(() => Assert.Contains("Welcome", cut.Markup));
        Assert.Contains("Your signing activity", cut.Markup);
    }

    [Fact]
    public async Task DashboardPage_ShowsStatisticsInsteadOfNavigationCopy()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context);
        var options = UiRenderTestHelpers.AddDatabase(context);
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenStatusService(new HttpClient(
            UiHttpMessageHandler.ForStatus(HardwareTokenStatusResponse.Unavailable("Worker unavailable.")))
        {
            BaseAddress = new Uri("http://localhost/")
        })));
        context.Services.Add(ServiceDescriptor.Singleton<ILogger<DashboardPage>>(NullLogger<DashboardPage>.Instance));

        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var queued = new SigningJob("queued", "queued.exe", ArtifactType.Exe);
        queued.AssignToUser(userId);
        queued.Enqueue();
        var processing = new SigningJob("processing", "processing.exe", ArtifactType.Exe);
        processing.AssignToUser(userId);
        processing.Enqueue();
        processing.StartProcessing();
        var failed = new SigningJob("failed", "failed.exe", ArtifactType.Exe);
        failed.AssignToUser(userId);
        failed.Enqueue();
        failed.StartProcessing();
        failed.RecordSignFailure("sign failed");
        var ready = new SigningJob("ready", "ready.exe", ArtifactType.Exe);
        ready.AssignToUser(userId);
        ready.Enqueue();
        ready.StartProcessing();
        ready.RecordSignSuccess();
        ready.RecordTimestampSuccess();
        ready.RecordVerifySuccess();
        ready.MarkReadyForDownload("artifact-ready");
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.AddRange(queued, processing, failed, ready);
            db.SaveChanges();
        }

        var cut = context.Render<DashboardPage>();
        cut.WaitForAssertion(() => Assert.Contains("dashboard-stat-total", cut.Markup));
        foreach (var label in new[] { "Total jobs", "Ready", "In progress", "Failed", "Expired" })
            Assert.Contains(label, cut.Markup);
        Assert.DoesNotContain("Admin Console", cut.Markup);
    }

    // AdminConsolePage_IsRemoved — DELETED (archaeology, Phase 1 cleanup)

    [Fact]
    public async Task MainLayout_AccountMenuProvidesProfileAndLogout()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity("Test")));
        context.Services.Add(ServiceDescriptor.Singleton<SealForge.Web.Services.INotificationService>(
            new UiNotificationService()));
        context.ComponentFactories.AddStub<SessionCoordinator>();
        context.ComponentFactories.AddStub<SessionStatusButton>();
        context.ComponentFactories.AddStub<NavMenu>();

        var cut = context.Render<MainLayout>();
        await cut.Find("button[title='Account']").ClickAsync(new MouseEventArgs());
        Assert.Contains("/profile", cut.Markup);
        Assert.Contains("/auth/signout", cut.Markup);
    }

    [Fact]
    public async Task MainLayout_MainContentReservesAppBarSpace()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context);
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity("Test")));
        context.Services.Add(ServiceDescriptor.Singleton<SealForge.Web.Services.INotificationService>(
            new UiNotificationService()));
        context.ComponentFactories.AddStub<SessionCoordinator>();
        context.ComponentFactories.AddStub<SessionStatusButton>();
        context.ComponentFactories.AddStub<NavMenu>();

        var cut = context.Render<MainLayout>(parameters => parameters
            .Add(layout => layout.Body, builder => builder.AddContent(0, "layout-body")));
        Assert.Contains("layout-body", cut.Markup);
    }

    [Fact]
    public async Task PublicLayout_MainContentReservesAppBarSpace()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity()));
        var cut = context.Render<PublicLayout>(parameters => parameters
            .Add(layout => layout.Body, builder => builder.AddContent(0, "public-body")));

        Assert.Contains("public-body", cut.Markup);
    }

    [Fact]
    public void AccountMenuTargetsHaveRoutedPages()
    {
        Assert.Contains("@page \"/profile\"", ReadFileFromWeb("Components/Pages/Profile.razor"));
        Assert.Contains("MapGet(\"/auth/signout\"", ReadFileFromWeb("Program.cs"));
    }

    // ── ApiDocs page ────────────────────────────────────────

    [Fact]
    public async Task ApiDocsPage_UsesInteractiveUserPolicy()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context);
        var cut = context.Render<ApiDocsPage>();

        Assert.Contains("Build with SealForge", cut.Markup);
        Assert.Contains("jobId", cut.Markup);
    }

    // ApiDocsPage_DoesNotUseArtifactTypeFormField — DELETED (archaeology, Phase 1 cleanup)
    // ApiDocsPage_DoesNotContainHealthEndpoint — DELETED (archaeology, Phase 1 cleanup)

    [Fact]
    public async Task ApiDocsPage_UsesJobIdNotExternalJobId()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context);
        var cut = context.Render<ApiDocsPage>();

        Assert.Contains("jobId", cut.Markup);
        Assert.DoesNotContain("externalJobId", cut.Markup);
    }

    // ── Sign page ───────────────────────────────────────────

    [Fact]
    public async Task SignPage_UsesInteractiveUserPolicy()
    {
        await using var context = CreateSignRenderContext(isAdmin: false);
        var cut = context.Render<SignPage>();
        cut.WaitForAssertion(() => Assert.Contains("Sign", cut.Markup));
        Assert.Contains("Upload", cut.Markup);
    }

    [Fact]
    public async Task SignPage_AdminApiClientLinkGuarded()
    {
        await using var userContext = CreateSignRenderContext(isAdmin: false);
        var userCut = userContext.Render<SignPage>();
        Assert.DoesNotContain("/admin/api-clients", userCut.Markup);

        await using var adminContext = CreateSignRenderContext(isAdmin: true);
        var adminCut = adminContext.Render<SignPage>();
        Assert.Contains("/admin/api-clients", adminCut.Markup);
    }

    [Fact]
    public async Task SignPage_UsesJobIdNotExternalJobId()
    {
        await using var context = CreateSignRenderContext(isAdmin: false);
        var cut = context.Render<SignPage>();
        Assert.Contains("jobId", cut.Markup);
        Assert.DoesNotContain("externalJobId", cut.Markup);
    }

    // ── Requests page ───────────────────────────────────────

    [Fact]
    public async Task RequestsPage_UsesInteractiveUserPolicy()
    {
        await using var context = CreateRequestsRenderContext(isAdmin: false);
        UiRenderTestHelpers.AddDatabase(context);
        var cut = context.Render<RequestsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Requests", cut.Markup));
    }

    [Fact]
    public async Task RequestsPage_AdminSeesJobs()
    {
        await using var context = CreateRequestsRenderContext(isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        var job = new SigningJob("admin-job-001", "admin.exe", ArtifactType.Exe);
        job.Enqueue();
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.Add(job);
            db.SaveChanges();
        }

        var cut = context.Render<RequestsPage>();
        cut.WaitForAssertion(() => Assert.Contains(job.Id.ToString(), cut.Markup));
        Assert.Contains("Job ID", cut.Markup);
    }

    [Fact]
    public async Task RequestsPage_NonAdminSeesLimitation()
    {
        await using var context = CreateRequestsRenderContext(isAdmin: false);
        UiRenderTestHelpers.AddDatabase(context);
        var cut = context.Render<RequestsPage>();
        cut.WaitForAssertion(() => Assert.Contains("tracking is available to administrators", cut.Markup,
            StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RequestsPage_ChecksAdminClaimBeforeQuerying()
    {
        await using var context = CreateRequestsRenderContext(isAdmin: false);
        var options = UiRenderTestHelpers.AddDatabase(context);
        var job = new SigningJob("admin-only-job", "admin-only.exe", ArtifactType.Exe);
        job.Enqueue();
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.Add(job);
            db.SaveChanges();
        }

        var cut = context.Render<RequestsPage>();
        cut.WaitForAssertion(() => Assert.Contains("tracking is available to administrators", cut.Markup,
            StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("admin-only-job", cut.Markup);
    }

    // ── Login redirects to /dashboard ───────────────────────

    [Fact]
    public void Login_PasswordSuccessRedirectsToDashboard()
    {
        var content = ReadFileFromWeb("Components/Pages/Login.razor");
        Assert.Contains("TryRedirectAfterLogin(result, \"/dashboard\"", content);
    }

    [Fact]
    public void Login_RecoveryCodeRedirectsToMfaReenroll()
    {
        var content = ReadFileFromWeb("Components/Pages/Login.razor");
        Assert.Contains("TryRedirectAfterLogin(result, \"/mfa-reenroll\"", content);
    }

    [Theory]
    [InlineData("Setup.razor", 1)]
    [InlineData("Login.razor", 2)]
    [InlineData("MfaReenroll.razor", 0)]
    [InlineData("PasswordReset.razor", 3)]
    public async Task EnterActions_AreScopedToInputsWithImmediateBinding(string pageFile, int expectedInputCount)
    {
        await using var context = pageFile switch
        {
            "Setup.razor" => CreateSetupRenderContext(),
            "Login.razor" => CreateLoginRenderContext(),
            "MfaReenroll.razor" => CreateMfaReenrollRenderContext(),
            "PasswordReset.razor" => CreatePasswordResetRenderContext(),
            _ => throw new ArgumentOutOfRangeException(nameof(pageFile), pageFile, null)
        };

        var fields = new List<IRenderedComponent<MudTextField<string>>>();
        if (pageFile == "Setup.razor")
        {
            var cut = context.Render<SetupPage>();
            fields.AddRange(cut.FindComponents<MudTextField<string>>());
        }
        else if (pageFile == "Login.razor")
        {
            var cut = context.Render<LoginPage>();
            cut.WaitForAssertion(() => Assert.Equal(expectedInputCount,
                cut.FindComponents<MudTextField<string>>().Count));
            fields.AddRange(cut.FindComponents<MudTextField<string>>());
        }
        else if (pageFile == "MfaReenroll.razor")
        {
            var cut = context.Render<MfaReenrollPage>();
            fields.AddRange(cut.FindComponents<MudTextField<string>>());
        }
        else if (pageFile == "PasswordReset.razor")
        {
            var cut = context.Render<PasswordResetPage>();
            fields.AddRange(cut.FindComponents<MudTextField<string>>());
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(pageFile), pageFile, null);
        }

        Assert.Equal(expectedInputCount, fields.Count);
        Assert.All(fields, field => Assert.True(field.Instance.Immediate));
        Assert.All(fields, field => Assert.True(field.Instance.OnKeyDown.HasDelegate));
    }

    [Fact]
    public async Task Login_RecoveryCodeEnterUsesRecoveryCodeAction()
    {
        await using var context = CreateLoginRenderContext();
        var cut = context.Render<LoginPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindComponents<MudTextField<string>>().Count));

        var currentStep = cut.Instance.GetType().GetProperty(
            "CurrentStep", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var showRecovery = cut.Instance.GetType().GetProperty(
            "_showRecovery", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var toggleRecovery = cut.Instance.GetType().GetMethod(
            "ToggleRecoveryMode", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var stateHasChanged = typeof(ComponentBase).GetMethod(
            "StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await cut.InvokeAsync(() =>
        {
            currentStep.SetValue(cut.Instance, Enum.Parse(currentStep.PropertyType, "Mfa"));
            showRecovery.SetValue(cut.Instance, false);
            toggleRecovery.Invoke(cut.Instance, null);
            stateHasChanged.Invoke(cut.Instance, null);
        });
        cut.WaitForAssertion(() => Assert.Contains("Recovery Code", cut.Markup));
        var recoveryField = cut.FindComponents<MudTextField<string>>()
            .Single(field => string.Equals(field.Instance.Label, "Recovery code", StringComparison.OrdinalIgnoreCase));

        Assert.True(recoveryField.Instance.Immediate);
        Assert.True(recoveryField.Instance.OnKeyDown.HasDelegate);
    }

    [Fact]
    public async Task MfaReenroll_GeneratesPngQrCodeDataUri()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.AddDatabase(context);
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISecretProtector>(new TestSecretProtector()));
        context.Services.Add(ServiceDescriptor.Singleton<ITotpVerificationService>(new UiTotpVerificationService()));
        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity([
                new System.Security.Claims.Claim(AuthConstants.AdminUserIdClaim, userId.ToString()),
                new System.Security.Claims.Claim(AuthConstants.DisplayNameClaim, "Test User")
            ], "Test")));

        var cut = context.Render<MfaReenrollPage>();
        cut.WaitForAssertion(() => Assert.Contains("data:image/png;base64,", cut.Markup));
        Assert.Contains("TOTP QR Code", cut.Markup);
    }

    [Fact]
    public void MfaReenroll_ContinueToApplicationRefreshesMfaSession()
    {
        var content = ReadFileFromWeb("Components/Pages/MfaReenroll.razor");

        Assert.Contains("/auth/mfa-reenroll-complete", content);
    }

    [Fact]
    public void Program_ProvidesMfaReenrollmentCompletionEndpoint()
    {
        var content = File.ReadAllText(Path.Combine(RepoRoot, "src", "SealForge.Web", "Program.cs"));

        Assert.Contains("MapGet(\"/auth/mfa-reenroll-complete\"", content);
        Assert.Contains("MfaAuthenticatedClaim", content);
    }

    // ── Blazor reconnect UI ──────────────────────────────────

    [Fact]
    public void App_ProvidesCustomReconnectModalInsteadOfFrameworkShadowDomFallback()
    {
        using var context = UiRenderTestHelpers.CreateContext();
        context.AddAsset("sealforge.styles.css", label: "SealForge.Web.styles.css");
        context.ComponentFactories.AddStub<Routes>();

        var cut = context.Render<App>();
        Assert.Contains("components-reconnect-modal", cut.Markup);
        Assert.Contains("Server connection status", cut.Markup);
    }

    [Fact]
    public void ReconnectModal_CoversEveryDotNet10ReconnectState()
    {
        var markup = ReadFileFromWeb("Components/Layout/ReconnectModal.razor");
        var styles = ReadFileFromWeb("Components/Layout/ReconnectModal.razor.css");
        var script = ReadFileFromWeb("Components/Layout/ReconnectModal.razor.js");

        Assert.Contains("<dialog id=\"components-reconnect-modal\"", markup);
        Assert.Contains("components-reconnect-first-attempt-visible", markup);
        Assert.Contains("components-reconnect-repeated-attempt-visible", markup);
        Assert.Contains("components-reconnect-failed-visible", markup);
        Assert.Contains("components-pause-visible", markup);
        Assert.Contains("components-resume-failed-visible", markup);

        Assert.Contains("components-reconnect-show", styles);
        Assert.Contains("components-reconnect-retrying", styles);
        Assert.Contains("components-reconnect-failed", styles);
        Assert.Contains("components-reconnect-paused", styles);
        Assert.Contains("components-reconnect-resume-failed", styles);

        Assert.Contains("Blazor.reconnect()", script);
        Assert.Contains("Blazor.resumeCircuit()", script);
        Assert.Contains("visibilitychange", script);
    }

    [Fact]
    public void ReconnectModal_UsesPersistedMudBlazorThemeForLightAndDarkModes()
    {
        var styles = ReadFileFromWeb("Components/Layout/ReconnectModal.razor.css");

        Assert.Contains("#components-reconnect-modal", styles);
        Assert.Contains("html[data-theme-mode=\"dark\"] #components-reconnect-modal", styles);
        Assert.Contains("var(--mud-palette-surface", styles);
        Assert.Contains("var(--mud-palette-text-primary", styles);
        Assert.Contains("var(--mud-palette-primary", styles);
        Assert.DoesNotContain("background-color: white", styles);
    }

    [Fact]
    public void ReconnectModal_CannotBeDismissedByUserCloseRequest()
    {
        using var context = UiRenderTestHelpers.CreateContext();
        context.AddAsset("reconnect-modal.js", label: "Components/Layout/ReconnectModal.razor.js");
        var cut = context.Render<ReconnectModal>();
        var dialog = cut.Find("dialog");

        Assert.Equal("none", dialog.GetAttribute("closedby"));
        Assert.Equal("status", cut.Find("[role='status']").GetAttribute("role"));
        Assert.Equal("button", cut.Find("#components-reconnect-button").GetAttribute("type"));
    }

    [Fact]
    public void ReconnectModal_RemovesContainerFocusRingButKeepsButtonFocusIndicator()
    {
        using var context = UiRenderTestHelpers.CreateContext();
        context.AddAsset("reconnect-modal.js", label: "Components/Layout/ReconnectModal.razor.js");
        var cut = context.Render<ReconnectModal>();

        var container = cut.Find(".components-reconnect-container");
        var retryButton = cut.Find("#components-reconnect-button");
        Assert.Null(container.GetAttribute("tabindex"));
        Assert.Equal("button", retryButton.GetAttribute("type"));
        Assert.Null(retryButton.GetAttribute("disabled"));
    }

    // ── No residual Microsoft scaffold in app.css ───────────

    // ── Modern UI layout classes (beta.3) ─────────────────────

    [Theory]
    [InlineData("Setup.razor", "Continue to Login")]
    [InlineData("MfaReenroll.razor", "Continue to Application")]
    public void RecoveryCodeSetup_UsesConsistentPresentation(string pageFile, string completionText)
    {
        Assert.Contains(pageFile, new[] { "Setup.razor", "MfaReenroll.razor" });
        using var context = UiRenderTestHelpers.CreateContext();
        var cut = context.Render<MfaEnrollmentPanel>(parameters => parameters
            .Add(component => component.ShowRecovery, true)
            .Add(component => component.RecoveryCodesDisplay, "CODE-1\nCODE-2")
            .Add(component => component.ContinueButtonText, completionText)
            .Add(component => component.OnCopyRecoveryCodes, () => { })
            .Add(component => component.OnProceed, () => { }));

        Assert.Contains("Recovery Codes", cut.Markup);
        Assert.Contains("Copy Recovery Codes", cut.Markup);
        Assert.Contains(completionText, cut.Markup);
        Assert.DoesNotContain("📋", cut.Markup);
        Assert.DoesNotContain("✅", cut.Markup);
    }

    private static BunitContext CreateSignRenderContext(bool isAdmin)
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: isAdmin);
        UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddConfiguration(context, "32m");
        context.Services.Add(ServiceDescriptor.Singleton<IArtifactStorage>(new UiArtifactStorage()));
        context.Services.Add(ServiceDescriptor.Singleton<IArtifactTypeDetector>(new UiArtifactTypeDetector()));
        context.Services.Add(ServiceDescriptor.Singleton<ITlsCertificateMetadataService>(new UiTlsCertificateMetadataService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ILogger<Sign>>(NullLogger<Sign>.Instance));
        context.Services.Add(ServiceDescriptor.Singleton<ISigningPermissionAuthorizationService>(
            new UiSigningPermissionAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(new StubSessionAuthorizationGuard()));
        return context;
    }

    private static BunitContext CreateSetupRenderContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity()));
        var secretProtector = new TestSecretProtector();
        context.Services.Add(ServiceDescriptor.Singleton<ISecretProtector>(secretProtector));
        context.Services.Add(ServiceDescriptor.Singleton<ITotpVerificationService>(new UiTotpVerificationService()));
        context.Services.Add(ServiceDescriptor.Singleton<InitialSetupService>(sp =>
            new InitialSetupService(NullLogger<InitialSetupService>.Instance, secretProtector)));
        context.Services.Add(ServiceDescriptor.Singleton<InitialSetupRestoreService>(
            (InitialSetupRestoreService)RuntimeHelpers.GetUninitializedObject(typeof(InitialSetupRestoreService))));
        context.Services.Add(ServiceDescriptor.Singleton<ILogger<Setup>>(NullLogger<Setup>.Instance));
        return context;
    }

    private static BunitContext CreateLoginRenderContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        var options = UiRenderTestHelpers.AddDatabase(context);
        using (var db = new SealForgeDbContext(options))
        {
            db.AuthRealms.Add(new AuthRealm(AuthRealm.LocalRealmName, "Local authentication", isBuiltIn: true));
            db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", "true"));
            db.SaveChanges();
        }
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity()));
        var auditService = new UiAuditService();
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(auditService));
        context.Services.Add(ServiceDescriptor.Scoped<InteractiveLoginService>(sp =>
            new InteractiveLoginService(
                sp.GetRequiredService<SealForgeDbContext>(),
                new TestInteractiveMfaPolicy(),
                new TestSecretProtector(),
                NullLogger<InteractiveLoginService>.Instance,
                auditService)));
        return context;
    }

    private static BunitContext CreateMfaReenrollRenderContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISecretProtector>(new TestSecretProtector()));
        context.Services.Add(ServiceDescriptor.Singleton<ITotpVerificationService>(new UiTotpVerificationService()));
        return context;
    }

    private static BunitContext CreatePasswordResetRenderContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity()));
        var auditService = new UiAuditService();
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(auditService));
        context.Services.Add(ServiceDescriptor.Describe(
            typeof(AdminPasswordResetService),
            typeof(AdminPasswordResetService),
            ServiceLifetime.Scoped));
        context.Services.Add(ServiceDescriptor.Singleton<IPasswordResetRateLimiter>(new UiPasswordResetRateLimiter()));
        return context;
    }

    private static BunitContext CreateRequestsRenderContext(bool isAdmin)
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: isAdmin);
        return context;
    }

}
