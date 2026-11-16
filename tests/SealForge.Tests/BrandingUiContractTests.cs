using Bunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Utilities;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;
using SealForge.Web.Components;
using SealForge.Web.Components.Layout;
using SealForge.Web.Components.Shared;
using SealForge.Web.Services;
using SealForge.Web.Theme;
using System.Security.Claims;
using LoginPage = SealForge.Web.Components.Pages.Login;

namespace SealForge.Tests;

/// <summary>
/// Coast &amp; Copper branding contract: palette, local font, app assets and
/// the compact head mark plus live wordmark used by the shell and login screen.
/// </summary>
public class BrandingUiContractTests
{
    private static readonly string WebProjectDir = FindWebProjectDir();

    [Fact]
    public void AppTheme_UsesCoastAndCopperLightPalette()
    {
        var palette = AppTheme.Instance.PaletteLight;

        AssertColor("#f7f8f5", palette.Background);
        AssertColor("#ffffff", palette.Surface);
        AssertColor("#203033", palette.TextPrimary);
        AssertColor("#56666a", palette.TextSecondary);
        AssertColor("#56666a", palette.Secondary);
        AssertColor("#56666a", palette.Tertiary);
        AssertColor("#316b73", palette.Primary);
        AssertColor("#ffffff", palette.PrimaryContrastText);
        AssertColor("#d8e1de", palette.LinesDefault);
        AssertColor("#7a8a8c", palette.LinesInputs);
        AssertColor("#f7f8f5", palette.BackgroundGray);
        AssertColor("#236a45", palette.Success);
        AssertColor("#a42c37", palette.Error);
        AssertColor("#865111", palette.Warning);
        AssertColor("#2b638a", palette.Info);
        AssertColor("#ffffff", palette.SuccessContrastText);
        AssertColor("#ffffff", palette.ErrorContrastText);
        AssertColor("#ffffff", palette.WarningContrastText);
        AssertColor("#ffffff", palette.InfoContrastText);
    }

    [Fact]
    public void AppTheme_UsesCoastAndCopperDarkPaletteAndDarkFilledLabels()
    {
        var palette = AppTheme.Instance.PaletteDark;

        AssertColor("#151b1d", palette.Background);
        AssertColor("#1c2426", palette.Surface);
        AssertColor("#eef5f3", palette.TextPrimary);
        AssertColor("#a7bcbb", palette.TextSecondary);
        AssertColor("#a7bcbb", palette.Secondary);
        AssertColor("#a7bcbb", palette.Tertiary);
        AssertColor("#87c2c6", palette.Primary);
        AssertColor("#151b1d", palette.PrimaryContrastText);
        AssertColor("#33454a", palette.LinesDefault);
        AssertColor("#7e8f94", palette.LinesInputs);
        AssertColor("#151b1d", palette.BackgroundGray);
        AssertColor("#91d2aa", palette.Success);
        AssertColor("#f29ca5", palette.Error);
        AssertColor("#e2bc74", palette.Warning);
        AssertColor("#9dc6e3", palette.Info);
        AssertColor("#151b1d", palette.SuccessContrastText);
        AssertColor("#151b1d", palette.ErrorContrastText);
        AssertColor("#151b1d", palette.WarningContrastText);
        AssertColor("#151b1d", palette.InfoContrastText);
    }

    [Fact]
    public void AppCss_DefinesCoastAndCopperVariablesAndLocalInterFont()
    {
        var css = ReadWebFile("wwwroot/app.css");

        Assert.Contains("@font-face", css);
        Assert.Contains("url(\"brand/inter.woff2\")", css);
        Assert.DoesNotContain("fonts.googleapis.com", css);
        Assert.Contains("--sf-bg: #f7f8f5;", css);
        Assert.Contains("--sf-surface: #ffffff;", css);
        Assert.Contains("--sf-text: #203033;", css);
        Assert.Contains("--sf-muted: #56666a;", css);
        Assert.Contains("--sf-accent: #316b73;", css);
        Assert.Contains("--sf-accent-hover: #28626a;", css);
        Assert.Contains("--sf-border: #d8e1de;", css);
        Assert.Contains("--sf-soft: #ebf2ef;", css);
        Assert.Contains("--sf-on-accent: #ffffff;", css);
        Assert.Contains("--sf-input-border: #7a8a8c;", css);
        Assert.Contains("--sf-bg: #151b1d;", css);
        Assert.Contains("--sf-surface: #1c2426;", css);
        Assert.Contains("--sf-text: #eef5f3;", css);
        Assert.Contains("--sf-muted: #a7bcbb;", css);
        Assert.Contains("--sf-accent: #87c2c6;", css);
        Assert.Contains("--sf-accent-hover: #a6d5d6;", css);
        Assert.Contains("--sf-border: #33454a;", css);
        Assert.Contains("--sf-soft: #243033;", css);
        Assert.Contains("--sf-on-accent: #151b1d;", css);
        Assert.Contains("--sf-input-border: #7e8f94;", css);
        Assert.DoesNotContain("#6366f1", css);
        Assert.DoesNotContain("#4f46e5", css);
        Assert.DoesNotContain("#4338ca", css);
        Assert.DoesNotContain("#818cf8", css);
        Assert.DoesNotContain("#a5b4fc", css);
        Assert.DoesNotContain("#8b5cf6", css);
        Assert.DoesNotContain("#a78bfa", css);
        Assert.DoesNotContain("rgba(79,70,229", css);
        // The visibility rules must out-specify `.sf-brand-logo img { display: block }`,
        // otherwise both theme images paint on top of each other in light mode.
        Assert.Contains(".sf-brand-logo img.sf-brand-logo__dark", css);
        Assert.Contains("html[data-theme-mode=\"dark\"] .sf-brand-logo img.sf-brand-logo__light", css);
        Assert.Contains("html[data-theme-mode=\"dark\"] .sf-brand-logo img.sf-brand-logo__dark", css);
        Assert.Contains(".sf-brand-logo__mark", css);
        Assert.Contains(".sf-brand-logo__text", css);
        // Manrope is the wordmark face only; Inter stays the UI/body font.
        Assert.Contains("url(\"brand/inter.woff2\") format(\"woff2\")", css);
        Assert.Matches(@"@font-face \{[^}]*font-family: ""Manrope"";[^}]*font-weight: 200 800;", css);
        Assert.Contains("url(\"brand/manrope.woff2\") format(\"woff2\")", css);
        Assert.Contains("--sf-font: \"Inter\"", css);
        // Square emblem: 32px desktop, 28px mobile.
        Assert.Matches(@"\.sf-brand-logo__mark \{[^}]*width: 2rem;[^}]*height: 2rem;", css);
        Assert.Matches(@"\.sf-brand-logo__mark \{[^}]*width: 1\.75rem;[^}]*height: 1\.75rem;", css);
        Assert.Matches(@"\.sf-brand-logo__text \{[^}]*font-family: ""Manrope"", var\(--sf-font\);", css);
        Assert.Matches(@"\.sf-brand-logo__text \{[^}]*font-size: 1\.1875rem;[^}]*font-weight: 600;", css);
        Assert.Matches(@"\.sf-brand-logo__text \{[^}]*font-size: 1\.125rem;", css);
        Assert.DoesNotContain(".sf-login-logo", css);
        Assert.DoesNotContain("max-width: 260px;", css);
        Assert.Contains("color: var(--sf-on-accent);", css);
    }

    [Fact]
    public async Task BrandLogo_RendersCompactHeadAndLiveWordmark()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        AddBrandAssets(context);
        var cut = context.Render<BrandLogo>();

        var logo = cut.Find(".sf-brand-logo");
        Assert.Equal("SealForge", logo.TextContent.Trim());

        var mark = logo.QuerySelector(".sf-brand-logo__mark");
        Assert.NotNull(mark);
        Assert.Equal("true", mark!.GetAttribute("aria-hidden"));

        var images = mark.QuerySelectorAll("img");
        Assert.Equal(2, images.Length);
        Assert.All(images, image =>
        {
            Assert.Equal(string.Empty, image.GetAttribute("alt"));
            Assert.Equal("1024", image.GetAttribute("width"));
            Assert.Equal("1024", image.GetAttribute("height"));
        });
        Assert.Contains(images, image => image.GetAttribute("src")!.Contains("head-on-light.svg", StringComparison.Ordinal));
        Assert.Contains(images, image => image.GetAttribute("src")!.Contains("head-on-dark.svg", StringComparison.Ordinal));
        Assert.DoesNotContain("logo-on-", mark.InnerHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void AppShell_UsesFingerprintedAppAssetsAndNoExternalFont()
    {
        var app = ReadWebFile("Components/App.razor");

        Assert.Contains("@Assets[\"app.css\"]", app);
        Assert.Contains("@Assets[\"favicon.svg\"]", app);
        Assert.Contains("@Assets[\"favicon.png\"]", app);
        Assert.Contains("@Assets[\"favicon.ico\"]", app);
        Assert.Contains("@Assets[\"apple-touch-icon.png\"]", app);
        Assert.DoesNotContain("fonts.googleapis.com", app);
    }

    [Fact]
    public async Task MainLayout_AppBarUsesCompactHeadAndLiveWordmark()
    {
        await using var context = CreateLayoutContext();
        var cut = context.Render<MainLayout>();

        var brandLink = cut.Find(".sf-appbar a[aria-label='SealForge']");
        var images = brandLink.QuerySelectorAll("img");

        Assert.Single(cut.FindAll(".sf-appbar .sf-brand-logo"));
        Assert.Equal("SealForge", brandLink.TextContent.Trim());
        Assert.Equal(2, images.Length);
        Assert.All(images, image => Assert.Equal(string.Empty, image.GetAttribute("alt")));
        Assert.Contains(images, image => image.GetAttribute("src")!.Contains("head-on-light.svg", StringComparison.Ordinal));
        Assert.Contains(images, image => image.GetAttribute("src")!.Contains("head-on-dark.svg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PublicLayout_AppBarUsesCompactHeadAndLiveWordmark()
    {
        await using var context = CreateLayoutContext();
        var cut = context.Render<PublicLayout>();

        var brandLink = cut.Find(".sf-public-appbar a[aria-label='SealForge']");
        var images = brandLink.QuerySelectorAll("img");

        Assert.Single(cut.FindAll(".sf-public-appbar .sf-brand-logo"));
        Assert.Equal("SealForge", brandLink.TextContent.Trim());
        Assert.Equal(2, images.Length);
        Assert.All(images, image => Assert.Equal(string.Empty, image.GetAttribute("alt")));
        Assert.Contains(images, image => image.GetAttribute("src")!.Contains("head-on-light.svg", StringComparison.Ordinal));
        Assert.Contains(images, image => image.GetAttribute("src")!.Contains("head-on-dark.svg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Login_UsesSingleHeaderBrandWithoutDuplicateCardLogo()
    {
        await using var context = CreateLoginContext();
        var cut = context.Render<PublicLayout>(p => p.Add(x => x.Body, b =>
        {
            b.OpenComponent<LoginPage>(0);
            b.CloseComponent();
        }));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".sf-login-card")));

        Assert.Single(cut.FindAll(".sf-brand-logo"));
        Assert.Empty(cut.FindAll(".sf-login-card .sf-brand-logo"));
        Assert.Equal("SealForge", cut.Find(".sf-public-appbar a[aria-label='SealForge']").TextContent.Trim());
    }

    private static void AssertColor(string expectedHex, MudColor actual)
        => Assert.Equal(expectedHex + "ff", actual.Value);

    private static BunitContext CreateLayoutContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddHttpContext(context, new ClaimsPrincipal(new ClaimsIdentity("Test")));
        context.Services.Add(ServiceDescriptor.Singleton<INotificationService>(new UiNotificationService()));
        context.ComponentFactories.AddStub<SessionCoordinator>();
        context.ComponentFactories.AddStub<SessionStatusButton>();
        context.ComponentFactories.AddStub<NavMenu>();
        AddBrandAssets(context);
        return context;
    }

    private static BunitContext CreateLoginContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        var options = UiRenderTestHelpers.AddDatabase(context);
        using (var db = new SealForgeDbContext(options))
        {
            db.AuthRealms.Add(new AuthRealm(AuthRealm.LocalRealmName, "Local authentication", isBuiltIn: true));
            db.RuntimeConfigurations.Add(new RuntimeConfiguration("SetupCompleted", "true"));
            db.SaveChanges();
        }

        UiRenderTestHelpers.AddHttpContext(context, new ClaimsPrincipal(new ClaimsIdentity()));
        var auditService = new UiAuditService();
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(auditService));
        context.Services.Add(ServiceDescriptor.Scoped<InteractiveLoginService>(sp =>
            new InteractiveLoginService(
                sp.GetRequiredService<SealForgeDbContext>(),
                new TestInteractiveMfaPolicy(),
                new TestSecretProtector(),
                NullLogger<InteractiveLoginService>.Instance,
                auditService)));
        AddBrandAssets(context);
        return context;
    }

    private static void AddBrandAssets(BunitContext context)
    {
        context.AddAsset("brand/head-on-light.svg", label: "brand/head-on-light.svg");
        context.AddAsset("brand/head-on-dark.svg", label: "brand/head-on-dark.svg");
    }

    private static string ReadWebFile(string relativePath)
    {
        var path = Path.Combine(WebProjectDir, relativePath);
        Assert.True(File.Exists(path), $"Expected file not found: {path}");
        return File.ReadAllText(path);
    }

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
}
