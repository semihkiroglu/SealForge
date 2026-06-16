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

    // ── NavMenu ─────────────────────────────────────────────

    [Fact]
    public void NavMenu_AdminLinksWrappedInAuthorizeView()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        // The Admin section heading and all admin links should be inside <AuthorizeView>
        Assert.Contains("<AuthorizeView>", content);
        Assert.Contains("<Authorized>", content);
        Assert.Contains("Admin</span>", content);
        Assert.Contains("admin/users", content);
    }

    [Fact]
    public void NavMenu_AdminSectionNotVisibleToUnauthenticated()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        // Admin nav items should NOT appear at the top level outside AuthorizeView
        // They should only appear inside <AuthorizeView>
        var authorizeViewIndex = content.IndexOf("<AuthorizeView>");
        Assert.True(authorizeViewIndex >= 0, "NavMenu must have <AuthorizeView>");

        var beforeAuth = content[..authorizeViewIndex];
        Assert.DoesNotContain("admin/", beforeAuth, StringComparison.OrdinalIgnoreCase);

        // But the Home link should still be visible without auth
        Assert.Contains("Home", beforeAuth);
    }

    [Fact]
    public void NavMenu_HomeLinkVisibleToAll()
    {
        var content = ReadFileFromWeb("Components/Layout/NavMenu.razor");
        // Home link should be before the <AuthorizeView> block
        var authorizeViewIndex = content.IndexOf("<AuthorizeView>");
        Assert.True(authorizeViewIndex >= 0);
        var beforeAuth = content[..authorizeViewIndex];
        Assert.Contains("Home", beforeAuth);
        Assert.Contains("house-door", beforeAuth);
    }

    // ── Public pages use PublicLayout ───────────────────────

    [Theory]
    [InlineData("Login.razor")]
    [InlineData("Setup.razor")]
    [InlineData("AccessDenied.razor")]
    [InlineData("Error.razor")]
    [InlineData("MfaReenroll.razor")]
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

    // ── Home page uses default layout (MainLayout with sidebar) ──

    [Fact]
    public void HomePage_UsesDefaultLayout()
    {
        var path = Path.Combine(WebProjectDir, "Components", "Pages", "Home.razor");
        Assert.True(File.Exists(path), "Home.razor not found");
        var content = File.ReadAllText(path);
        // Home should NOT have @layout — let it inherit the default (MainLayout)
        Assert.DoesNotContain("@layout", content);
    }

    // ── No residual Microsoft scaffold in app.css ───────────

    [Fact]
    public void AppCss_NoMicrosoftScaffoldRemnants()
    {
        var content = ReadFileFromWeb("wwwroot/app.css");
        Assert.DoesNotContain("learn.microsoft.com", content, StringComparison.OrdinalIgnoreCase);
    }
}
