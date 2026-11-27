#pragma warning disable CS8618

using Bunit;
using System.Reflection;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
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
using SealForge.Web.Services;
using QRCoder;
using SignPage = SealForge.Web.Components.Pages.Jobs;
using ApiDocsPage = SealForge.Web.Components.Pages.ApiDocs;
using DashboardPage = SealForge.Web.Components.Pages.Dashboard;
using RequestsPage = SealForge.Web.Components.Pages.Jobs;
using LoginPage = SealForge.Web.Components.Pages.Login;
using MfaReenrollPage = SealForge.Web.Components.Pages.MfaReenroll;
using SetupPage = SealForge.Web.Components.Pages.Setup;
using PasswordResetPage = SealForge.Web.Components.Pages.PasswordReset;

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

    public static TheoryData<string> ListPagesWithActionsColumn => new()
    {
        "Components/Pages/Jobs.razor",
        "Components/Pages/Admin/Jobs/Index.razor",
        "Components/Pages/Admin/SigningAssignments/Index.razor",
        "Components/Pages/Admin/Audit/Index.razor",
        "Components/Pages/Admin/LdapRealms/Index.razor",
        "Components/Pages/Admin/Users/Index.razor",
        "Components/Pages/Admin/LoginLimit/Index.razor",
        "Components/Pages/Admin/ApiClients/Index.razor",
        "Components/Pages/Admin/Tokens/Index.razor"
    };

    [Theory]
    [MemberData(nameof(ListPagesWithActionsColumn))]
    public void EveryListActionsHeaderAndCell_UsesSharedCompactCellClass(string relativePath)
    {
        var content = ReadFileFromWeb(relativePath);

        var headers = Regex.Matches(content, "<MudTh\\b[^>]*>\\s*Actions\\s*</MudTh>");
        var header = Assert.Single(headers.Cast<Match>());
        Assert.Contains("sf-table-actions-cell", ClassTokens(header.Value), StringComparer.Ordinal);

        var cells = Regex.Matches(content, "<MudTd\\b[^>]*DataLabel=\"Actions\"[^>]*>");
        var cell = Assert.Single(cells.Cast<Match>());
        Assert.Contains("sf-table-actions-cell", ClassTokens(cell.Value), StringComparer.Ordinal);
    }

    [Fact]
    public void SharedInputActionGroup_AlignsActionWithFieldBorderBox()
    {
        var css = ReadFileFromWeb("wwwroot/app.css");
        var group = Regex.Match(css, "\\.sf-input-action-group\\s*\\{([^}]*)\\}");
        Assert.True(group.Success, "Expected a .sf-input-action-group rule in app.css");

        var declarations = group.Groups[1].Value;
        Assert.Matches("align-items\\s*:\\s*flex-start\\s*;", declarations);
        // MudBlazor's outlined field reserves label room with asymmetric
        // margins; the group owns that room so the button matches the border.
        Assert.Matches("padding-top\\s*:\\s*8px\\s*;", declarations);
        Assert.Matches("padding-bottom\\s*:\\s*4px\\s*;", declarations);
        Assert.Matches(
            @"\.sf-input-action-group\s+\.mud-input-control\.mud-input-outlined-with-label\s*\{[^}]*margin-top\s*:\s*0\s*;[^}]*margin-bottom\s*:\s*0\s*;",
            css);
        Assert.Matches(
            @"\.sf-input-action-group\s+\.mud-tooltip-root\s*\{[^}]*display\s*:\s*flex\s*;",
            css);
    }

    [Fact]
    public void SharedActionsCellCss_StaysNarrowRightAlignedAndNonWrapping()
    {
        var css = ReadFileFromWeb("wwwroot/app.css");
        var rule = Regex.Match(css, "\\.sf-table-actions-cell\\s*\\{([^}]*)\\}");
        Assert.True(rule.Success, "Expected a .sf-table-actions-cell rule in app.css");

        var declarations = rule.Groups[1].Value;
        Assert.Matches("white-space\\s*:\\s*nowrap\\s*;", declarations);
        Assert.Matches("width\\s*:\\s*1%\\s*;", declarations);
        Assert.Matches("text-align\\s*:\\s*right\\s*;", declarations);
    }

    [Fact]
    public void MainLayout_FooterStaysInsideMainContentAndUsesProductSlogan()
    {
        var layout = ReadFileFromWeb("Components/Layout/MainLayout.razor");
        var mainStart = layout.IndexOf("<MudMainContent", StringComparison.Ordinal);
        var footerStart = layout.IndexOf("<footer class=\"sf-footer\">", StringComparison.Ordinal);
        var mainEnd = layout.IndexOf("</MudMainContent>", StringComparison.Ordinal);

        Assert.True(mainStart >= 0, "Expected MudMainContent in MainLayout.razor");
        Assert.True(footerStart > mainStart, "Expected the footer inside MudMainContent so the drawer offset applies");
        Assert.True(footerStart < mainEnd, "Expected the footer before the closing MudMainContent tag");
        var footer = layout[footerStart..mainEnd];
        var sloganStart = footer.IndexOf("<div class=\"sf-footer__meta\">", StringComparison.Ordinal);
        var brandStart = footer.IndexOf("<div class=\"sf-footer__brand\">", StringComparison.Ordinal);
        Assert.True(sloganStart >= 0 && brandStart > sloganStart, "Expected the slogan before right-side brand and copyright");

        var slogan = footer[sloganStart..brandStart];
        var brand = footer[brandStart..];
        Assert.Contains("Sign code, keep your keys.", slogan);
        Assert.Equal("Sign code, keep your keys.", Regex.Replace(slogan, "<[^>]+>", string.Empty).Trim());
        Assert.DoesNotContain("·", footer);
        Assert.DoesNotContain("SealForge", slogan);
        Assert.DoesNotContain("&copy;", slogan);
        Assert.Contains("SealForge", brand);
        Assert.Contains("ToString(3)", brand);
        Assert.Contains("&copy;", brand);
        Assert.DoesNotContain("sf-footer__sep", footer);
        var css = ReadFileFromWeb("wwwroot/app.css");
        Assert.Matches(
            @"\.sf-footer__inner\s*\{[^}]*flex-wrap\s*:\s*wrap\s*;",
            css);
        Assert.Matches(
            @"@media\s*\(max-width:\s*600px\)\s*\{[\s\S]*?\.sf-footer__inner,\s*\.sf-footer__brand,\s*\.sf-footer__meta\s*\{[^}]*justify-content\s*:\s*center\s*;",
            css);
        Assert.DoesNotContain("Self-hosted code signing", layout);
    }

    private static string[] ClassTokens(string tag)
    {
        var classAttribute = Regex.Match(tag, "\\bClass=\"([^\"]*)\"");
        Assert.True(classAttribute.Success, $"Expected a Class attribute on: {tag}");
        return classAttribute.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public async Task NavMenu_HasCorrectAuthStructure()
    {
        await using var unauthenticated = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(unauthenticated, authenticated: false);
        var publicCut = unauthenticated.Render<NavMenu>();
        Assert.DoesNotContain("/admin/", publicCut.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/jobs", publicCut.Markup);

        await using var userContext = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(userContext);
        var userCut = userContext.Render<NavMenu>();
        Assert.Contains("/jobs", userCut.Markup);
        Assert.Contains("API Docs", userCut.Markup);
        Assert.DoesNotContain("/admin/", userCut.Markup, StringComparison.OrdinalIgnoreCase);

        await using var adminContext = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(adminContext, isAdmin: true);
        var adminCut = adminContext.Render<NavMenu>();
        Assert.Contains("/admin/users", adminCut.Markup);
        Assert.Contains("/admin/clients", adminCut.Markup);
        Assert.Contains("/admin/jobs", adminCut.Markup);
    }

    [Fact]
    public async Task NavMenu_AdminSeesEveryAdminSurface()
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
            "/admin/clients",
            "/admin/signing-permissions",
            "/admin/jobs",
            "/admin/audit",
            "/admin/realms",
            "/admin/tokens",
            "/admin/login-limits"
        };

        foreach (var route in expectedRoutes)
            Assert.Contains(route, renderedRoutes);

        Assert.DoesNotContain("/admin/backup", renderedRoutes);
    }

    [Fact]
    public void BackupAndRestoreHaveNoWebEntryPoints()
    {
        var program = ReadFileFromWeb("Program.cs");
        Assert.DoesNotContain("/admin/backup", program);
        Assert.DoesNotContain("/admin/db-restore", program);
        Assert.DoesNotContain("/admin/restore", program);
        Assert.DoesNotContain("MapInitialSetupRestoreEndpoint", program);
        Assert.DoesNotContain("Restore from Backup", ReadFileFromWeb("Components/Pages/Setup.razor"));
        Assert.DoesNotContain(typeof(Program).Assembly.GetTypes(), type =>
            type.GetCustomAttributes<RouteAttribute>().Any(route => route.Template == "/admin/backup"));
    }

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
        context.Services.Add(ServiceDescriptor.Singleton<ILogger<Jobs>>(NullLogger<Jobs>.Instance));
        context.Services.Add(ServiceDescriptor.Singleton<ISigningPermissionAuthorizationService>(
            new UiSigningPermissionAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(new StubSessionAuthorizationGuard()));

        var cut = context.Render<SignPage>();
        cut.WaitForAssertion(() => Assert.Contains("Upload", cut.Markup));
        Assert.Empty(cut.FindAll("input[type='file']"));
        Assert.Contains("/api-docs", cut.Markup);
        await cut.FindAll("button")
            .Single(button => button.TextContent.Trim() == "New")
            .ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input[type='file']")));
    }

    [Fact]
    public void HomePage_IsRedirectOnly()
    {
        var path = Path.Combine(WebProjectDir, "Components", "Pages", "Home.razor");
        Assert.True(File.Exists(path), "Home.razor not found");
        var content = File.ReadAllText(path);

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
        UiRenderTestHelpers.AddHealthSnapshot(context);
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
        UiRenderTestHelpers.AddHealthSnapshot(context);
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
        cut.WaitForAssertion(() => Assert.Contains("aria-label=\"Total jobs\"", cut.Markup));
        foreach (var label in new[] { "Total jobs", "Ready", "In progress", "Failed", "Expired" })
            Assert.Contains(label, cut.Markup);
    }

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
        Assert.DoesNotContain("mud-text-secondary", cut.Find(".sf-account-username").ClassList);
        Assert.Equal(2, cut.FindAll(".sf-account-popover .mud-menu-item-icon").Count);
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

    [Fact]
    public async Task ApiDocsPage_ShowsDecorativeSealMarksForBothThemes()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context);
        var cut = context.Render<ApiDocsPage>();

        var marks = cut.FindAll(".sf-api-hero-mark");

        Assert.Collection(
            marks,
            mark =>
            {
                Assert.Contains("sf-api-hero-mark__light", mark.GetAttribute("class"));
                Assert.Contains("brand/symbol-on-dark.svg", mark.GetAttribute("src"), StringComparison.Ordinal);
                Assert.Equal(string.Empty, mark.GetAttribute("alt"));
                Assert.Equal("true", mark.GetAttribute("aria-hidden"));
            },
            mark =>
            {
                Assert.Contains("sf-api-hero-mark__dark", mark.GetAttribute("class"));
                Assert.Contains("brand/symbol-on-light.svg", mark.GetAttribute("src"), StringComparison.Ordinal);
                Assert.Equal(string.Empty, mark.GetAttribute("alt"));
                Assert.Equal("true", mark.GetAttribute("aria-hidden"));
            });

        var css = ReadFileFromWeb("wwwroot/app.css");
        Assert.Matches(@"\.sf-api-hero-mark__light\s*\{\s*display:\s*block\s*;", css);
        Assert.Matches(@"\.sf-api-hero-mark__dark\s*\{\s*display:\s*none\s*;", css);
        Assert.Matches(
            @"html\[data-theme-mode=""dark""\]\s+\.sf-api-hero-mark__light\s*\{\s*display:\s*none\s*;",
            css);
        Assert.Matches(
            @"html\[data-theme-mode=""dark""\]\s+\.sf-api-hero-mark__dark\s*\{\s*display:\s*block\s*;",
            css);
    }

    [Fact]
    public async Task SignPage_UsesInteractiveUserPolicy()
    {
        await using var context = CreateSignRenderContext(isAdmin: false);
        var cut = context.Render<SignPage>();
        cut.WaitForAssertion(() => Assert.Contains("Sign", cut.Markup));
        Assert.Contains("Upload", cut.Markup);
    }

    [Fact]
    public async Task JobsPage_UsesInteractiveUserPolicyForTracking()
    {
        await using var context = CreateRequestsRenderContext(isAdmin: false);
        UiRenderTestHelpers.AddDatabase(context);
        var cut = context.Render<RequestsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Jobs", cut.Markup));
    }

    [Fact]
    public async Task JobsPage_AdminSeesOwnJobs()
    {
        await using var context = CreateRequestsRenderContext(isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        var job = new SigningJob("admin-job-001", "admin.exe", ArtifactType.Exe);
        job.AssignToUser(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));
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
    public async Task JobsPage_NonAdminSeesOwnEmptyJobList()
    {
        await using var context = CreateRequestsRenderContext(isAdmin: false);
        UiRenderTestHelpers.AddDatabase(context);
        var cut = context.Render<RequestsPage>();
        cut.WaitForAssertion(() => Assert.Contains("You have no signing jobs yet.", cut.Markup,
            StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task JobsPage_DoesNotExposeUnownedJobsToAnInteractiveUser()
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
        cut.WaitForAssertion(() => Assert.Contains("You have no signing jobs yet.", cut.Markup,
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
        var options = UiRenderTestHelpers.AddDatabase(context);
        await using var db = new SealForgeDbContext(options);
        await db.Database.EnsureCreatedAsync();

        // Seed a non-local realm so the account label uses a real realm name.
        var realm = new AuthRealm("corp", AuthRealmProviderType.Ldap);
        var otherRealm = new AuthRealm("archive", AuthRealmProviderType.Ldap);
        await db.AuthRealms.AddAsync(realm);
        await db.AuthRealms.AddAsync(otherRealm);
        await db.SaveChangesAsync();

        // Put another realm first so a missing realm filter returns the wrong identity.
        var user = new User("John Doe");
        user.AddIdentity(new UserIdentity("archive-user", otherRealm, "uid=archive-user,dc=archive", isLdap: true));
        user.AddIdentity(new UserIdentity("jdoe", realm, "uid=jdoe,ou=users,dc=corp,dc=com", isLdap: true));
        db.Users.Add(user);
        await db.SaveChangesAsync();

        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISecretProtector>(new TestSecretProtector()));
        context.Services.Add(ServiceDescriptor.Singleton<ITotpVerificationService>(new UiTotpVerificationService()));
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity([
                new System.Security.Claims.Claim(AuthConstants.AdminUserIdClaim, user.Id.ToString()),
                new System.Security.Claims.Claim(AuthConstants.RealmIdClaim, realm.Id.ToString())
            ], "Test")));

        var cut = context.Render<MfaReenrollPage>();
        cut.WaitForAssertion(() => Assert.Contains("data:image/png;base64,", cut.Markup));
        Assert.Contains("TOTP QR Code", cut.Markup);

        // Verify the QR encodes the correct otpauth URI by regenerating from the component's secret.
        var generatedSecret = (string?)cut.Instance.GetType().GetField(
            "generatedSecret", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cut.Instance);
        Assert.NotNull(generatedSecret);
        var base64 = (string?)cut.Instance.GetType().GetField(
            "qrCodeBase64", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cut.Instance);
        Assert.NotNull(base64);

        var issuer = Uri.EscapeDataString("SealForge");
        var account = Uri.EscapeDataString("jdoe@corp");
        var expectedUri = $"otpauth://totp/{issuer}:{account}?secret={Uri.EscapeDataString(generatedSecret!)}&issuer={issuer}&algorithm=SHA1&digits=6&period=30";

        using var qrGenerator = new QRCoder.QRCodeGenerator();
        using var qrData = qrGenerator.CreateQrCode(expectedUri, QRCoder.QRCodeGenerator.ECCLevel.M);
        var qrCode = new PngByteQRCode(qrData);
        var expectedBytes = qrCode.GetGraphic(4);
        Assert.Equal(expectedBytes, Convert.FromBase64String(base64));
    }

    [Fact]
    public async Task MfaReenroll_FailsClosed_WhenIdentityNotFound()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        var options = UiRenderTestHelpers.AddDatabase(context);
        await using var db = new SealForgeDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var userId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity([
                new System.Security.Claims.Claim(AuthConstants.AdminUserIdClaim, userId.ToString()),
                new System.Security.Claims.Claim(AuthConstants.RealmIdClaim, Guid.NewGuid().ToString())
            ], "Test")));

        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISecretProtector>(new TestSecretProtector()));
        context.Services.Add(ServiceDescriptor.Singleton<ITotpVerificationService>(new UiTotpVerificationService()));

        var cut = context.Render<MfaReenrollPage>();
        cut.WaitForAssertion(() => Assert.Contains("Could not find your account", cut.Markup));
        Assert.DoesNotContain("data:image/png;base64,", cut.Markup);
        Assert.DoesNotContain("Verify & Complete", cut.Markup);
        Assert.DoesNotContain("Enter Verification Code", cut.Markup);
    }

    [Fact]
    public async Task TotpQrGenerator_UrlHasCorrectContract()
    {
        var base64 = TotpQrGenerator.GenerateQrCodeBase64("alice", "local", "JBSWY3DPEHPK3PXP");
        Assert.NotNull(base64);
        Assert.StartsWith("iVBORw0KGgo", base64, StringComparison.Ordinal);

        // Verify the QR encodes the correct otpauth URI by regenerating.
        var issuer = Uri.EscapeDataString("SealForge");
        var account = Uri.EscapeDataString("alice@local");
        var expectedUri = $"otpauth://totp/{issuer}:{account}?secret=JBSWY3DPEHPK3PXP&issuer={issuer}&algorithm=SHA1&digits=6&period=30";

        using var qrGenerator = new QRCoder.QRCodeGenerator();
        using var qrData = qrGenerator.CreateQrCode(expectedUri, QRCoder.QRCodeGenerator.ECCLevel.M);
        var qrCode = new PngByteQRCode(qrData);
        var expectedBytes = qrCode.GetGraphic(4);
        Assert.Equal(expectedBytes, Convert.FromBase64String(base64));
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
    public async Task Setup_ProceedToTotpGeneratesCorrectQrCode()
    {
        await using var context = CreateSetupRenderContext(seedLocalRealm: true);

        var cut = context.Render<Setup>();

        await cut.InvokeAsync(() =>
        {
            typeof(Setup).GetProperty("DisplayName", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(cut.Instance, "Admin User");
            typeof(Setup).GetProperty("AdminUsername", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(cut.Instance, "bootstrap-admin");
            typeof(Setup).GetProperty("Password", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(cut.Instance, "SecureP@ssw0rd!");
            typeof(Setup).GetProperty("ConfirmPassword", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(cut.Instance, "SecureP@ssw0rd!");
            typeof(Setup).GetField("_activeIndex", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(cut.Instance, 1);
        });

        await cut.InvokeAsync(async () =>
        {
            var method = typeof(Setup).GetMethod("ProceedToTotpAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)method.Invoke(cut.Instance, null)!;
        });

        var secret = (string?)cut.Instance.GetType().GetProperty("TotpSecret", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cut.Instance);
        var qrBase64 = (string?)cut.Instance.GetType().GetProperty("TotpQrCodeBase64", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cut.Instance);
        Assert.NotNull(secret);
        Assert.NotEmpty(secret);
        Assert.NotNull(qrBase64);
        Assert.StartsWith("iVBORw0KGgo", qrBase64, StringComparison.Ordinal);

        var expected = TotpQrGenerator.GenerateQrCodeBase64("bootstrap-admin", "Local", secret!);
        Assert.Equal(expected, qrBase64);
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
        context.Services.Add(ServiceDescriptor.Singleton<ILogger<Jobs>>(NullLogger<Jobs>.Instance));
        context.Services.Add(ServiceDescriptor.Singleton<ISigningPermissionAuthorizationService>(
            new UiSigningPermissionAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(new StubSessionAuthorizationGuard()));
        return context;
    }

    private static BunitContext CreateSetupRenderContext(bool seedLocalRealm = false)
    {
        var context = UiRenderTestHelpers.CreateContext();
        var options = UiRenderTestHelpers.AddDatabase(context);
        if (seedLocalRealm)
        {
            using var db = new SealForgeDbContext(options);
            db.AuthRealms.Add(new AuthRealm("Local", AuthRealmProviderType.Local));
            db.SaveChanges();
        }
        UiRenderTestHelpers.AddHttpContext(context, new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity()));
        var secretProtector = new TestSecretProtector();
        context.Services.Add(ServiceDescriptor.Singleton<ISecretProtector>(secretProtector));
        context.Services.Add(ServiceDescriptor.Singleton<ITotpVerificationService>(new UiTotpVerificationService()));
        context.Services.Add(ServiceDescriptor.Singleton<InitialSetupService>(sp =>
            new InitialSetupService(NullLogger<InitialSetupService>.Instance, secretProtector)));
        context.Services.Add(ServiceDescriptor.Singleton<ILogger<Setup>>(NullLogger<Setup>.Instance));
        return context;
    }

    private static BunitContext CreateLoginRenderContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        var options = UiRenderTestHelpers.AddDatabase(context);
        using (var db = new SealForgeDbContext(options))
        {
            db.AuthRealms.Add(new AuthRealm("Local authentication", AuthRealmProviderType.Local));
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
        => CreateSignRenderContext(isAdmin);

}
