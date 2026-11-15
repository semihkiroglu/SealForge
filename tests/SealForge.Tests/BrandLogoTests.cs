using Bunit;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Web.Components;
using SealForge.Web.Components.Layout;
using SealForge.Web.Components.Shared;
using SealForge.Web.Services;
using System.Security.Claims;

namespace SealForge.Tests;

public class BrandLogoTests
{
    [Fact]
    public async Task Logo_IsOneAccessibleImageWithBothThemeAssets()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        var cut = context.Render<BrandLogo>(p => p.Add(x => x.Class, "placement-test"));
        var logo = cut.Find("[role='img']");
        Assert.Equal("SealForge", logo.GetAttribute("aria-label"));
        Assert.Contains("placement-test", logo.ClassList);
        Assert.Equal(2, cut.FindAll("img").Count);
        Assert.EndsWith("logo-on-light.svg", cut.Find(".sf-brand-logo__light").GetAttribute("src"));
        Assert.EndsWith("logo-on-dark.svg", cut.Find(".sf-brand-logo__dark").GetAttribute("src"));
        Assert.All(cut.FindAll("img"), image => Assert.Equal("", image.GetAttribute("alt")));
        Assert.Empty(logo.TextContent.Trim());
    }

    [Fact]
    public async Task PublicHeader_UsesLogoWithoutASecondTypedWordmark()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.AddHttpContext(context, new ClaimsPrincipal(new ClaimsIdentity()));
        var cut = context.Render<PublicLayout>();
        var home = cut.Find("a[href='/']");
        Assert.NotNull(home.QuerySelector(".sf-brand-logo"));
        Assert.Empty(home.TextContent.Trim());
    }

    [Fact]
    public async Task ApplicationHeader_KeepsDashboardLinkAndAccountActions()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddHttpContext(context, new ClaimsPrincipal(new ClaimsIdentity("Test")));
        context.Services.AddSingleton<INotificationService>(new UiNotificationService());
        context.ComponentFactories.AddStub<SessionCoordinator>();
        context.ComponentFactories.AddStub<SessionStatusButton>();
        context.ComponentFactories.AddStub<NavMenu>();
        var cut = context.Render<MainLayout>();
        var home = cut.Find("a[href='/dashboard']");
        Assert.NotNull(home.QuerySelector(".sf-brand-logo"));
        Assert.Empty(home.TextContent.Trim());
        Assert.NotNull(cut.Find("button[title='Account']"));
    }
}
