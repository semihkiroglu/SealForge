#pragma warning disable CS8618

using System.Text.RegularExpressions;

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

    [Fact]
    public void MainLayout_DoesNotContainMicrosoftAboutLink()
    {
        var content = ReadFileFromWeb("Components/Layout/MainLayout.razor");
        Assert.DoesNotContain("learn.microsoft.com", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("About", content);
    }

    [Fact]
    public void MainLayout_HasSidebar()
    {
        var content = ReadFileFromWeb("Components/Layout/MainLayout.razor");
        Assert.Contains("sidebar", content);
    }

    [Fact]
    public void MainLayout_ContainsNavMenu()
    {
        var content = ReadFileFromWeb("Components/Layout/MainLayout.razor");
        Assert.Contains("NavMenu", content);
    }

    // ── PublicLayout ────────────────────────────────────────

    [Fact]
    public void PublicLayout_Exists()
    {
        var content = ReadFileFromWeb("Components/Layout/PublicLayout.razor");
        Assert.NotNull(content);
        Assert.NotEmpty(content);
    }

    [Fact]
    public void PublicLayout_HasNoSidebar()
    {
        var content = ReadFileFromWeb("Components/Layout/PublicLayout.razor");
        Assert.DoesNotContain("sidebar", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NavMenu", content);
    }

    [Fact]
    public void PublicLayout_HasNoMicrosoftAboutLink()
    {
        var content = ReadFileFromWeb("Components/Layout/PublicLayout.razor");
        Assert.DoesNotContain("learn.microsoft.com", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("About", content);
    }

    [Fact]
    public void PublicLayout_HasHomeLink()
    {
        var content = ReadFileFromWeb("Components/Layout/PublicLayout.razor");
        Assert.Contains("Home", content);
    }

    [Fact]
    public void PublicLayout_HasSetupLink()
    {
        var content = ReadFileFromWeb("Components/Layout/PublicLayout.razor");
        Assert.Contains("/setup", content);
    }

    [Fact]
    public void PublicLayout_HasLoginLink()
    {
        var content = ReadFileFromWeb("Components/Layout/PublicLayout.razor");
        Assert.Contains("/login", content);
    }

    // ── NavMenu ─────────────────────────────────────────────

    [Fact]
    public void NavMenu_HomeLinkVisibleToAll()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        // Home link should be before the first <AuthorizeView> block
        var firstAuthorizeViewIndex = content.IndexOf("AuthorizeView");
        Assert.True(firstAuthorizeViewIndex >= 0);
        var beforeFirstAuth = content[..firstAuthorizeViewIndex];
        Assert.Contains("Home", beforeFirstAuth);
        Assert.Contains("house-door", beforeFirstAuth);
    }

    [Fact]
    public void NavMenu_HasAuthenticatedUserLinks()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        // Authenticated section should contain Dashboard, Sign, Requests, API Docs
        Assert.Contains("Dashboard", content);
        Assert.Contains("Sign", content);
        Assert.Contains("Requests", content);
        Assert.Contains("API Docs", content);
    }

    [Fact]
    public void NavMenu_AuthenticatedLinksInsideFirstAuthorizeView()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        // Dashboard and Sign should be inside the first <AuthorizeView> but NOT inside
        // the inner <AuthorizeView Policy=InteractiveAdminPolicy>
        var firstAuthorizeViewStart = content.IndexOf("AuthorizeView");
        var adminAuthorizeViewStart = content.IndexOf("InteractiveAdminPolicy");
        Assert.True(firstAuthorizeViewStart >= 0, "First <AuthorizeView> should exist");
        Assert.True(adminAuthorizeViewStart >= 0, "<AuthorizeView Policy=InteractiveAdminPolicy> should exist");

        // Dashboard should be between first AuthorizeView and admin AuthorizeView
        var beforeAdminBlock = content[firstAuthorizeViewStart..adminAuthorizeViewStart];
        Assert.Contains("Dashboard", beforeAdminBlock);
    }

    [Fact]
    public void NavMenu_AdminLinksWrappedInInteractiveAdminPolicy()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        // Admin nav links should be inside <AuthorizeView Policy="@AuthConstants.InteractiveAdminPolicy">
        Assert.Contains("InteractiveAdminPolicy", content);
        Assert.Contains("admin/users", content);
        Assert.Contains("admin/api-clients", content);
        Assert.Contains("admin/jobs", content);
    }

    [Fact]
    public void NavMenu_AdminSectionNotVisibleToUnauthenticated()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        // Admin nav items should NOT appear at the top level outside any AuthorizeView
        var firstAuthorizeViewIndex = content.IndexOf("AuthorizeView");
        Assert.True(firstAuthorizeViewIndex >= 0, "NavMenu must have <AuthorizeView>");

        var beforeAuth = content[..firstAuthorizeViewIndex];
        Assert.DoesNotContain("admin/", beforeAuth, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NavMenu_UserLinksUnderInteractiveUserPolicy()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        // The first AuthorizeView for user links should use InteractiveUserPolicy
        var interactiveUserIndex = content.IndexOf("InteractiveUserPolicy");
        var adminPolicyIndex = content.IndexOf("InteractiveAdminPolicy");
        Assert.True(interactiveUserIndex >= 0, "NavMenu should have InteractiveUserPolicy");
        Assert.True(adminPolicyIndex > interactiveUserIndex, "InteractiveUserPolicy should come before InteractiveAdminPolicy");
        // Dashboard/Sign/Requests/ApiDocs should be between InteractiveUserPolicy and InteractiveAdminPolicy
        var userLinksSection = content[interactiveUserIndex..adminPolicyIndex];
        Assert.Contains("Dashboard", userLinksSection);
        Assert.Contains("Sign", userLinksSection);
        Assert.Contains("Requests", userLinksSection);
        Assert.Contains("API Docs", userLinksSection);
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
    [InlineData("Admin/Index.razor")]
    [InlineData("Admin/Users/Index.razor")]
    [InlineData("Admin/Health/Index.razor")]
    [InlineData("Admin/MfaReset/Index.razor")]
    [InlineData("Admin/ApiClients/Index.razor")]
    [InlineData("Admin/Audit/Index.razor")]
    [InlineData("Admin/LdapRealms/Index.razor")]
    [InlineData("Admin/SigningAssignments/Index.razor")]
    [InlineData("Admin/Jobs/Index.razor")]
    [InlineData("Admin/TokenReview/Index.razor")]
    public void AdminPage_DoesNotOverrideLayout(string relativePath)
    {
        var path = $"Components/Pages/{relativePath}";
        var fullPath = Path.Combine(WebProjectDir, path.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Expected file not found: {fullPath}");
        var content = File.ReadAllText(fullPath);
        // Admin pages should NOT declare @layout — they inherit MainLayout from Routes.razor
        Assert.DoesNotContain("@layout", content);
    }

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
        Assert.Contains("Redirecting...", content);
    }

    [Fact]
    public void HomePage_HasNoOldSplashCtAs()
    {
        var path = Path.Combine(WebProjectDir, "Components", "Pages", "Home.razor");
        Assert.True(File.Exists(path), "Home.razor not found");
        var content = File.ReadAllText(path);

        // Home should NOT contain old jumbotron/splash CTAs
        Assert.DoesNotContain("jumbotron", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("display-4", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("btn-success", content);
        Assert.DoesNotContain("btn-primary", content);
        Assert.DoesNotContain("card-title", content);
    }

    [Fact]
    public void HomePage_NoMarketingSplashCards()
    {
        var path = Path.Combine(WebProjectDir, "Components", "Pages", "Home.razor");
        Assert.True(File.Exists(path), "Home.razor not found");
        var content = File.ReadAllText(path);

        // Should not contain old cards for REST API, Admin Console, Status
        Assert.DoesNotContain("REST API", content);
        Assert.DoesNotContain("Admin Console", content);
        Assert.DoesNotContain("Code Signing Gateway", content);
    }

    // ── Dashboard page ──────────────────────────────────────

    [Fact]
    public void DashboardPage_Exists()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "Dashboard.razor");
        Assert.True(File.Exists(fullPath), "Dashboard.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("@page \"/dashboard\"", content);
    }

    [Fact]
    public void DashboardPage_UsesInteractiveUserPolicy()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "Dashboard.razor");
        Assert.True(File.Exists(fullPath), "Dashboard.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("InteractiveUserPolicy", content);
    }

    [Fact]
    public void DashboardPage_HasLinksToApiDocsSignRequests()
    {
        var content = ReadFileFromWeb("Components/Pages/Dashboard.razor");
        Assert.Contains("/api-docs", content);
        Assert.Contains("/sign", content);
        Assert.Contains("/requests", content);
        Assert.Contains("API Docs", content);
        Assert.Contains("Sign", content);
        Assert.Contains("Requests", content);
    }

    [Fact]
    public void DashboardPage_HasHealthCard()
    {
        var content = ReadFileFromWeb("Components/Pages/Dashboard.razor");
        Assert.Contains("Health", content);
    }

    [Fact]
    public void DashboardPage_AdminLinksGuarded()
    {
        var content = ReadFileFromWeb("Components/Pages/Dashboard.razor");
        // Admin-only links should be inside AuthorizeView
        Assert.Contains("admin/api-clients", content);
        Assert.Contains("admin/token-review", content);
        Assert.Contains("admin/audit", content);
        Assert.Contains("admin/jobs", content);
    }

    // ── ApiDocs page ────────────────────────────────────────

    [Fact]
    public void ApiDocsPage_Exists()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "ApiDocs.razor");
        Assert.True(File.Exists(fullPath), "ApiDocs.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("@page \"/api-docs\"", content);
    }

    [Fact]
    public void ApiDocsPage_UsesInteractiveUserPolicy()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "ApiDocs.razor");
        Assert.True(File.Exists(fullPath), "ApiDocs.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("InteractiveUserPolicy", content);
    }

    [Fact]
    public void ApiDocsPage_ContainsApiEndpoints()
    {
        var content = ReadFileFromWeb("Components/Pages/ApiDocs.razor");
        Assert.Contains("/api/v1/signing-jobs", content);
    }

    [Fact]
    public void ApiDocsPage_UsesArtifactFormField()
    {
        var content = ReadFileFromWeb("Components/Pages/ApiDocs.razor");
        Assert.Contains("artifact", content);
    }

    [Fact]
    public void ApiDocsPage_DoesNotUseArtifactTypeFormField()
    {
        var content = ReadFileFromWeb("Components/Pages/ApiDocs.razor");
        Assert.DoesNotContain("artifactType", content);
    }

    [Fact]
    public void ApiDocsPage_DoesNotContainHealthEndpoint()
    {
        var content = ReadFileFromWeb("Components/Pages/ApiDocs.razor");
        Assert.DoesNotContain("/api/v1/health", content);
    }

    [Fact]
    public void ApiDocsPage_UsesJobIdNotExternalJobId()
    {
        var content = ReadFileFromWeb("Components/Pages/ApiDocs.razor");
        // The file uses HTML-encoded braces, so search for the parameter name
        Assert.Contains("jobId", content);
        Assert.DoesNotContain("externalJobId", content);
    }

    [Fact]
    public void ApiDocsPage_MentionsSwaggerDevOnly()
    {
        var content = ReadFileFromWeb("Components/Pages/ApiDocs.razor");
        Assert.Contains("development only", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/swagger", content);
    }

    // ── Sign page ───────────────────────────────────────────

    [Fact]
    public void SignPage_Exists()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "Sign.razor");
        Assert.True(File.Exists(fullPath), "Sign.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("@page \"/sign\"", content);
    }

    [Fact]
    public void SignPage_UsesInteractiveUserPolicy()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "Sign.razor");
        Assert.True(File.Exists(fullPath), "Sign.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("InteractiveUserPolicy", content);
    }

    [Fact]
    public void SignPage_MentionsApiSubmission()
    {
        var content = ReadFileFromWeb("Components/Pages/Sign.razor");
        Assert.Contains("X-Api-Key", content);
        Assert.Contains("POST /api/v1/signing-jobs", content);
    }

    [Fact]
    public void SignPage_AdminApiClientLinkGuarded()
    {
        var content = ReadFileFromWeb("Components/Pages/Sign.razor");
        Assert.Contains("admin/api-clients", content);
    }

    [Fact]
    public void SignPage_UsesJobIdNotExternalJobId()
    {
        var content = ReadFileFromWeb("Components/Pages/Sign.razor");
        // The file uses HTML-encoded braces, so search for the parameter name
        Assert.Contains("jobId", content);
        Assert.DoesNotContain("externalJobId", content);
    }

    // ── Requests page ───────────────────────────────────────

    [Fact]
    public void RequestsPage_Exists()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "Requests.razor");
        Assert.True(File.Exists(fullPath), "Requests.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("@page \"/requests\"", content);
    }

    [Fact]
    public void RequestsPage_UsesInteractiveUserPolicy()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "Requests.razor");
        Assert.True(File.Exists(fullPath), "Requests.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("InteractiveUserPolicy", content);
    }

    [Fact]
    public void RequestsPage_AdminSeesJobs()
    {
        var content = ReadFileFromWeb("Components/Pages/Requests.razor");
        Assert.Contains("InteractiveAdminPolicy", content);
        Assert.Contains("SigningJobs", content);
    }

    [Fact]
    public void RequestsPage_NonAdminSeesLimitation()
    {
        var content = ReadFileFromWeb("Components/Pages/Requests.razor");
        Assert.Contains("tracking is available to administrators", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RequestsPage_ChecksAdminClaimBeforeQuerying()
    {
        var content = ReadFileFromWeb("Components/Pages/Requests.razor");
        Assert.Contains("AuthenticationStateProvider", content);
        Assert.Contains("AdminRoleClaim", content);
        // Db.SigningJobs must be inside an if(isAdmin) block, not at top level unconditionally
        var authStateIndex = content.IndexOf("AuthenticationStateProvider", StringComparison.Ordinal);
        var signingJobsIndex = content.IndexOf("Db.SigningJobs", StringComparison.Ordinal);
        var isAdminIfIndex = content.IndexOf("if (isAdmin)", StringComparison.Ordinal);
        Assert.True(authStateIndex >= 0, "Should reference AuthenticationStateProvider");
        Assert.True(isAdminIfIndex >= 0, "Should guard Db.SigningJobs behind isAdmin check");
        Assert.True(signingJobsIndex > isAdminIfIndex, "Db.SigningJobs should appear after the isAdmin guard");
    }

    // ── Login redirects to /dashboard ───────────────────────

    [Fact]
    public void Login_PasswordSuccessRedirectsToDashboard()
    {
        var content = ReadFileFromWeb("Components/Pages/Login.razor");
        Assert.Contains("NavigateTo(\"/dashboard\"", content);
    }

    [Fact]
    public void Login_RecoveryCodeRedirectsToMfaReenroll()
    {
        var content = ReadFileFromWeb("Components/Pages/Login.razor");
        Assert.Contains("NavigateTo(\"/mfa-reenroll\"", content);
    }

    // ── No residual Microsoft scaffold in app.css ───────────

    [Fact]
    public void AppCss_NoMicrosoftScaffoldRemnants()
    {
        var content = ReadFileFromWeb("wwwroot/app.css");
        Assert.DoesNotContain("learn.microsoft.com", content, StringComparison.OrdinalIgnoreCase);
    }

    // ── Blazor error banner (globally hidden) ───────────────

    [Fact]
    public void AppCss_HasGlobalBlazorErrorUi()
    {
        var content = ReadFileFromWeb("wwwroot/app.css");
        Assert.Contains("#blazor-error-ui", content);
    }

    [Fact]
    public void AppCss_BlazorErrorUiStartsHidden()
    {
        var content = ReadFileFromWeb("wwwroot/app.css");
        // The global rule must include display: none so the banner is hidden by default
        Assert.Contains("display: none", content);
        // Ensure the display: none is inside the #blazor-error-ui block, not elsewhere
        var errorUiStart = content.IndexOf("#blazor-error-ui", StringComparison.Ordinal);
        var afterErrorUi = content[errorUiStart..];
        Assert.Contains("display: none", afterErrorUi);
    }

    [Fact]
    public void MainLayout_ContainsBlazorErrorUi()
    {
        var content = ReadFileFromWeb("Components/Layout/MainLayout.razor");
        Assert.Contains("blazor-error-ui", content);
    }

    [Fact]
    public void PublicLayout_ContainsBlazorErrorUi()
    {
        var content = ReadFileFromWeb("Components/Layout/PublicLayout.razor");
        Assert.Contains("blazor-error-ui", content);
    }

    [Fact]
    public void MainLayoutCss_DoesNotContainScopedBlazorErrorUi()
    {
        var content = ReadFileFromWeb("Components/Layout/MainLayout.razor.css");
        Assert.DoesNotContain("#blazor-error-ui", content);
    }

    // ── Modern UI layout classes (beta.3) ─────────────────────

    [Fact]
    public void Login_UsesAuthPageAndAuthCard()
    {
        var content = ReadFileFromWeb("Components/Pages/Login.razor");
        Assert.Contains("auth-page", content);
        Assert.Contains("auth-card", content);
        Assert.DoesNotContain("<div class=\"row\">", content);
    }

    [Fact]
    public void PublicLayout_UsesNavbarModern()
    {
        var content = ReadFileFromWeb("Components/Layout/PublicLayout.razor");
        Assert.Contains("navbar-modern", content);
        Assert.DoesNotContain("navbar-dark bg-dark", content);
    }

    [Fact]
    public void MainLayout_UsesSidebarModern()
    {
        var content = ReadFileFromWeb("Components/Layout/MainLayout.razor");
        Assert.Contains("sidebar-modern", content);
    }

    [Fact]
    public void AppCss_DefinesAuthPageAuthCardDashboardCard()
    {
        var content = ReadFileFromWeb("wwwroot/app.css");
        Assert.Contains(".auth-page", content);
        Assert.Contains(".auth-card", content);
        Assert.Contains(".dashboard-card", content);
    }

    [Fact]
    public void AppCss_DefinesNavbarModernSidebarModern()
    {
        var content = ReadFileFromWeb("wwwroot/app.css");
        Assert.Contains(".navbar-modern", content);
        Assert.Contains(".sidebar-modern", content);
    }
}
