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

    // ── PublicLayout ────────────────────────────────────────

    // ── NavMenu ─────────────────────────────────────────────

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
        // Dashboard is now in the public section (before any AuthorizeView)
        // Authenticated user links (Sign, Requests, API Docs) are inside InteractiveUserPolicy
        var firstAuthorizeViewStart = content.IndexOf("AuthorizeView");
        var adminAuthorizeViewStart = content.IndexOf("InteractiveAdminPolicy");
        Assert.True(firstAuthorizeViewStart >= 0, "First <AuthorizeView> should exist");
        Assert.True(adminAuthorizeViewStart >= 0, "<AuthorizeView Policy=InteractiveAdminPolicy> should exist");

        // Authenticated links should be before admin block
        var beforeAdminBlock = content[firstAuthorizeViewStart..adminAuthorizeViewStart];
        Assert.Contains("Sign", beforeAdminBlock);
        Assert.Contains("Requests", beforeAdminBlock);
        Assert.Contains("API Docs", beforeAdminBlock);
    }

    [Fact]
    public void NavMenu_AdminLinksWrappedInInteractiveAdminPolicy()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        Assert.Contains("InteractiveAdminPolicy", content);
        Assert.Contains("admin/users", content);
        Assert.Contains("admin/api-clients", content);
        Assert.Contains("admin/jobs", content);
    }

    [Fact]
    public void NavMenu_DoesNotExposeRemovedAdminConsole()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");

        Assert.DoesNotContain("Admin Console", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Href=\"/admin\"", content, StringComparison.Ordinal);
    }

    [Fact]
    public void NavMenu_ContainsEveryAdminSurfaceFromRemovedConsole()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        var expectedRoutes = new[]
        {
            "/admin/health",
            "/admin/users",
            "/admin/api-clients",
            "/admin/signing-assignments",
            "/admin/jobs",
            "/admin/audit",
            "/admin/ldap-realms",
            "/admin/tokens",
            "/admin/backup",
            "/admin/login-limits"
        };

        foreach (var route in expectedRoutes)
        {
            Assert.Contains($"Href=\"{route}\"", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NavMenu_UsesConsolidatedBackupRouteWithoutDuplicateRestoreLink()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");

        Assert.Contains("Href=\"/admin/backup\"", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Href=\"/admin/db-restore\"", content, StringComparison.Ordinal);
    }

    [Fact]
    public void NavMenu_AdminSectionNotVisibleToUnauthenticated()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        var firstAuthorizeViewIndex = content.IndexOf("AuthorizeView");
        Assert.True(firstAuthorizeViewIndex >= 0, "NavMenu must have <AuthorizeView>");

        var beforeAuth = content[..firstAuthorizeViewIndex];
        Assert.DoesNotContain("admin/", beforeAuth, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NavMenu_UserLinksUnderInteractiveUserPolicy()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        var interactiveUserIndex = content.IndexOf("InteractiveUserPolicy");
        var adminPolicyIndex = content.IndexOf("InteractiveAdminPolicy");
        Assert.True(interactiveUserIndex >= 0, "NavMenu should have InteractiveUserPolicy");
        Assert.True(adminPolicyIndex > interactiveUserIndex, "InteractiveUserPolicy should come before InteractiveAdminPolicy");
        var userLinksSection = content[interactiveUserIndex..adminPolicyIndex];
        Assert.Contains("Sign", userLinksSection);
        Assert.Contains("Requests", userLinksSection);
        Assert.Contains("API Docs", userLinksSection);
    }

    [Fact]
    public void SignPage_ProvidesInteractiveUploadAndKeepsApiDocumentation()
    {
        var content = ReadFileFromWeb("Components/Pages/Sign.razor");

        Assert.Contains("<MudFileUpload", content);
        Assert.Contains("FilesChanged=\"OnFileSelected\"", content);
        Assert.Contains("StoreInputAsync", content);
        Assert.Contains("ArtifactTypeDetector.DetectAsync", content);
        Assert.Contains("Db.SigningJobs.Add", content);
        Assert.Contains("PollStatusAsync", content);
        Assert.Contains("POST /api/v1/signing-jobs", content);
        Assert.Contains("/api-docs", content);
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
        var path = $"Components/Pages/{relativePath}";
        var fullPath = Path.Combine(WebProjectDir, path.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Expected file not found: {fullPath}");
        var content = File.ReadAllText(fullPath);
        // Admin pages should NOT declare @layout — they inherit MainLayout from Routes.razor
        Assert.DoesNotContain("@layout", content);
    }

    [Fact]
    public void LegacyTokenReviewRoute_RedirectsToTokens()
    {
        var content = File.ReadAllText(Path.Combine(RepoRoot, "src", "SealForge.Web", "Program.cs"));

        Assert.Contains(
            "app.MapGet(\"/admin/token-review\", () => Results.Redirect(\"/admin/tokens\", permanent: true))",
            content,
            StringComparison.Ordinal);
        Assert.Contains(
            ".RequireAuthorization(AuthConstants.InteractiveAdminPolicy);",
            content,
            StringComparison.Ordinal);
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
        Assert.Contains("Loading SealForge...", content);
    }

    // ── Dashboard page ──────────────────────────────────────

    [Fact]
    public void DashboardPage_UsesInteractiveUserPolicy()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "Dashboard.razor");
        Assert.True(File.Exists(fullPath), "Dashboard.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("InteractiveUserPolicy", content);
    }

    [Fact]
    public void DashboardPage_ShowsStatisticsInsteadOfNavigationCopy()
    {
        var content = ReadFileFromWeb("Components/Pages/Dashboard.razor");
        Assert.Contains("Total jobs", content);
        Assert.Contains("Ready", content);
        Assert.Contains("In progress", content);
        Assert.Contains("Failed", content);
        Assert.Contains("Expired", content);
        Assert.Contains("Db.SigningJobs", content);
        Assert.Contains("CountAsync", content);
        Assert.DoesNotContain("Admin Console", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Href=\"/admin\"", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AdminConsolePage_IsRemoved()
    {
        var adminConsolePath = Path.Combine(
            WebProjectDir,
            "Components",
            "Pages",
            "Admin",
            "Index.razor");

        Assert.False(File.Exists(adminConsolePath));
    }

    [Fact]
    public void MainLayout_AccountMenuProvidesProfileAndLogout()
    {
        var content = ReadFileFromWeb("Components/Layout/MainLayout.razor");

        Assert.Contains("OnClick=\"@menuCtx.ToggleAsync\"", content, StringComparison.Ordinal);
        Assert.Contains("Href=\"/profile\"", content, StringComparison.Ordinal);
        Assert.Contains("Href=\"/auth/signout\"", content, StringComparison.Ordinal);
    }

    [Fact]
    public void MainLayout_MainContentReservesAppBarSpace()
    {
        var content = ReadFileFromWeb("Components/Layout/MainLayout.razor");

        Assert.Contains("<MudMainContent Class=\"px-6 pt-18 pt-sm-20 pb-6", content, StringComparison.Ordinal);
        Assert.DoesNotContain("<MudMainContent Class=\"pa-6", content, StringComparison.Ordinal);
    }

    [Fact]
    public void PublicLayout_MainContentReservesAppBarSpace()
    {
        var content = ReadFileFromWeb("Components/Layout/PublicLayout.razor");

        Assert.Contains("<MudMainContent Class=\"pt-14 pt-sm-16", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AccountMenuTargetsHaveRoutedPages()
    {
        Assert.Contains("@page \"/profile\"", ReadFileFromWeb("Components/Pages/Profile.razor"));
        Assert.Contains("MapGet(\"/auth/signout\"", ReadFileFromWeb("Program.cs"));
    }

    // ── ApiDocs page ────────────────────────────────────────

    [Fact]
    public void ApiDocsPage_UsesInteractiveUserPolicy()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "ApiDocs.razor");
        Assert.True(File.Exists(fullPath), "ApiDocs.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("InteractiveUserPolicy", content);
    }

    [Fact]
    public void ApiDocsPage_DoesNotUseArtifactTypeFormField()
    {
        var content = ReadFileFromWeb("Components/Pages/ApiDocs.razor");
        // ApiDocs contains example JSON with "artifactType" as a property name,
        // which is the actual API schema response. Ensure there's no Blazor form
        // field binding (MudSelect, MudTextField) that would indicate a live form control.
        Assert.DoesNotContain("@bind-Value=\"artifactType\"", content);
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

    // ── Sign page ───────────────────────────────────────────

    [Fact]
    public void SignPage_UsesInteractiveUserPolicy()
    {
        var fullPath = Path.Combine(WebProjectDir, "Components", "Pages", "Sign.razor");
        Assert.True(File.Exists(fullPath), "Sign.razor not found");
        var content = File.ReadAllText(fullPath);
        Assert.Contains("InteractiveUserPolicy", content);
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
        Assert.Contains("TryRedirectAfterLogin(result, \"/dashboard\"", content);
    }

    [Fact]
    public void Login_RecoveryCodeRedirectsToMfaReenroll()
    {
        var content = ReadFileFromWeb("Components/Pages/Login.razor");
        Assert.Contains("TryRedirectAfterLogin(result, \"/mfa-reenroll\"", content);
    }

    [Theory]
    [InlineData("Setup.razor", 6)]
    [InlineData("Login.razor", 3)]
    [InlineData("MfaReenroll.razor", 0)]
    [InlineData("PasswordReset.razor", 3)]
    public void EnterActions_AreScopedToInputsWithImmediateBinding(string pageFile, int expectedInputCount)
    {
        var content = ReadFileFromWeb($"Components/Pages/{pageFile}");
        var inputHandlers = Regex.Matches(content, @"<MudTextField\b[\s\S]*?/>")
            .Select(match => match.Value)
            .Where(field => field.Contains("OnKeyDown=", StringComparison.Ordinal))
            .ToList();

        Assert.DoesNotContain("<div @onkeydown=", content);
        Assert.Equal(expectedInputCount, inputHandlers.Count);
        Assert.All(inputHandlers, field => Assert.Contains("Immediate=\"true\"", field));
    }

    [Fact]
    public void Login_RecoveryCodeEnterUsesRecoveryCodeAction()
    {
        var content = ReadFileFromWeb("Components/Pages/Login.razor");
        var recoveryCodeInput = Regex.Matches(content, @"<MudTextField\b[\s\S]*? />")
            .Select(match => match.Value)
            .SingleOrDefault(field => field.Contains("@bind-Value=\"RecoveryCode\"", StringComparison.Ordinal));

        Assert.NotNull(recoveryCodeInput);
        Assert.Contains("OnKeyDown=\"OnRecoveryCodeKeyDown\"", recoveryCodeInput);
        Assert.Matches(
            @"private async Task OnRecoveryCodeKeyDown\([\s\S]*?await LoginWithRecoveryCode\(\);",
            content);
    }

    [Fact]
    public void MfaReenroll_GeneratesPngQrCodeDataUri()
    {
        var content = ReadFileFromWeb("Components/Pages/MfaReenroll.razor");

        // QR generation code still lives in MfaReenroll code-behind (BeginSetup)
        Assert.Contains("QRCoder.PngByteQRCode", content);

        // QR display is now in the shared enrollment panel
        var panelContent = ReadFileFromWeb("Components/Shared/MfaEnrollmentPanel.razor");
        Assert.Contains("data:image/png;base64,", panelContent);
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
        var content = ReadFileFromWeb("Components/App.razor");

        Assert.Contains("@Assets[\"SealForge.Web.styles.css\"]", content);
        Assert.Contains("<ReconnectModal />", content);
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
        var markup = ReadFileFromWeb("Components/Layout/ReconnectModal.razor");
        var script = ReadFileFromWeb("Components/Layout/ReconnectModal.razor.js");

        Assert.Contains("closedby=\"none\"", markup);
        Assert.Contains("addEventListener(\"cancel\"", script);
        Assert.Contains("event.preventDefault()", script);
    }

    [Fact]
    public void ReconnectModal_RemovesContainerFocusRingButKeepsButtonFocusIndicator()
    {
        var styles = ReadFileFromWeb("Components/Layout/ReconnectModal.razor.css");

        Assert.Contains("outline: none;", styles);
        Assert.Contains("#components-reconnect-modal button:focus-visible", styles);
    }

    // ── No residual Microsoft scaffold in app.css ───────────

    // ── Modern UI layout classes (beta.3) ─────────────────────

    [Theory]
    [InlineData("Setup.razor", "Continue to Login")]
    [InlineData("MfaReenroll.razor", "Continue to Application")]
    public void RecoveryCodeSetup_UsesConsistentPresentation(string pageFile, string completionText)
    {
        var content = ReadFileFromWeb($"Components/Pages/{pageFile}");

        // Recovery code presentation: MfaReenroll delegates to the shared component,
        // Setup keeps recovery codes inline in the page
        var recoverySource = pageFile == "MfaReenroll.razor"
            ? ReadFileFromWeb("Components/Shared/MfaEnrollmentPanel.razor")
            : content;

        Assert.Contains("Label=\"Recovery Codes\"", recoverySource);
        Assert.Contains("Lines=\"10\"", recoverySource);
        Assert.Contains("Color=\"Color.Secondary\"", recoverySource);
        Assert.Contains("Copy Recovery Codes", recoverySource);
        Assert.Contains("FullWidth=\"true\"", recoverySource);
        Assert.Contains(completionText, content);
        Assert.DoesNotContain("📋", content);
        Assert.DoesNotContain("✅", content);
    }

}
