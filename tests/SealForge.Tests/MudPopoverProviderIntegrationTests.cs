using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace SealForge.Tests;

/// <summary>
/// Integration tests verifying that MudPopoverProvider renders the required
/// <c>mud-popover-provider</c> container element in the DOM.
///
/// The provider was added to MainLayout in UI-014 and is required for
/// MudPopover-based components (MudMenu, MudAutocomplete, MudTooltip, etc.)
/// to render correctly.
/// </summary>
public class MudPopoverProviderIntegrationTests
{
    /// <summary>
    /// Renders MudPopoverProvider and asserts the container div is present.
    /// </summary>
    [Fact]
    public async Task MudPopoverProvider_RendersContainerDiv()
    {
        // Arrange
        await using var ctx = new BunitContext();
        ctx.JSInterop.SetupVoid("mudPopover.initialize", _ => true);
        ctx.JSInterop.SetupVoid("mudPopover.connect", _ => true);
        ctx.JSInterop.Setup<int>("mudpopoverHelper.countProviders", _ => true)
            .SetResult(1);
        ctx.Services.AddMudServices();

        // Act
        var cut = ctx.Render<MudPopoverProvider>();

        // Assert
        var providerElement = cut.Find(".mud-popover-provider");
        Assert.NotNull(providerElement);
    }

    /// <summary>
    /// Renders a component containing both MudPopoverProvider and a MudPopover,
    /// then asserts the provider element exists in the DOM.
    /// </summary>
    [Fact]
    public async Task ComponentWithMudPopover_HasProviderInDom()
    {
        // Arrange
        await using var ctx = new BunitContext();
        ctx.JSInterop.SetupVoid("mudPopover.initialize", _ => true);
        ctx.JSInterop.SetupVoid("mudPopover.connect", _ => true);
        ctx.JSInterop.SetupVoid("mudElementReference.initialize", _ => true);
        ctx.JSInterop.Setup<int>("mudpopoverHelper.countProviders", _ => true)
            .SetResult(1);
        ctx.Services.AddMudServices();

        // Act — render a component tree that mirrors the real layout
        var cut = ctx.Render(builder =>
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopover>(1);
            builder.CloseComponent();
        });

        // Assert
        var providerElement = cut.Find(".mud-popover-provider");
        Assert.NotNull(providerElement);
    }

    /// <summary>
    /// Renders a simple test component that includes a MudMenu (which uses
    /// MudPopover internally), with MudPopoverProvider in the tree, and
    /// asserts the provider container exists.
    /// </summary>
    [Fact]
    public async Task MudMenuWithProvider_RendersPopoverProvider()
    {
        // Arrange
        await using var ctx = new BunitContext();
        ctx.JSInterop.SetupVoid("mudPopover.initialize", _ => true);
        ctx.JSInterop.SetupVoid("mudPopover.connect", _ => true);
        ctx.JSInterop.SetupVoid("mudElementReference.initialize", _ => true);
        ctx.JSInterop.SetupVoid("mudMenu.initialize", _ => true);
        ctx.JSInterop.Setup<int>("mudpopoverHelper.countProviders", _ => true)
            .SetResult(1);
        ctx.Services.AddMudServices();

        // Act — render a MudMenu inside MudPopoverProvider
        var cut = ctx.Render(builder =>
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudMenu>(1);
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(childBuilder =>
            {
                childBuilder.OpenComponent<MudMenuItem>(0);
                childBuilder.AddAttribute(1, "Href", "/test");
                childBuilder.AddAttribute(2, "ChildContent", (RenderFragment)(itemBuilder =>
                {
                    itemBuilder.AddContent(0, "Test Item");
                }));
                childBuilder.CloseComponent();
            }));
            builder.CloseComponent();
        });

        // Assert
        var providerElement = cut.Find(".mud-popover-provider");
        Assert.NotNull(providerElement);
    }

    /// <summary>
    /// Verifies that MudPopoverProvider renders exactly one
    /// <c>mud-popover-provider</c> element.
    /// </summary>
    [Fact]
    public async Task MudPopoverProvider_RendersExactlyOneProviderElement()
    {
        // Arrange
        await using var ctx = new BunitContext();
        ctx.JSInterop.SetupVoid("mudPopover.initialize", _ => true);
        ctx.JSInterop.SetupVoid("mudPopover.connect", _ => true);
        ctx.JSInterop.Setup<int>("mudpopoverHelper.countProviders", _ => true)
            .SetResult(1);
        ctx.Services.AddMudServices();

        // Act
        var cut = ctx.Render<MudPopoverProvider>();

        // Assert
        var elements = cut.FindAll(".mud-popover-provider");
        Assert.Single(elements);
    }
}
