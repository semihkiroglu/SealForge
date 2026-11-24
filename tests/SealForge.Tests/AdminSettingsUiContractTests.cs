using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application;
using SealForge.Application.Interfaces;
using SettingsPage = SealForge.Web.Components.Pages.Admin.Settings.Index;

namespace SealForge.Tests;

public sealed class AdminSettingsUiContractTests
{
    [Fact]
    public async Task SigningSettings_RenderAndPersistThroughRuntimeConfigurationService()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        var runtime = new RecordingRuntimeConfigurationService();
        context.Services.Add(ServiceDescriptor.Singleton<IRuntimeConfigurationService>(runtime));

        var cut = context.Render<SettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Admin — Runtime Settings", cut.Markup));

        // The internal category sidebar renders one settings section at a time.
        var signingCategory = cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Signing");
        await signingCategory.ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='setting-timestamp-url']")));

        // No TSA is injected by default; the field is editable and explains the
        // fail-closed behavior when empty.
        Assert.Single(cut.FindAll("[data-testid='setting-pkcs11-modules']"));
        Assert.Contains("No default is applied", cut.Markup);

        Input(cut, "setting-timestamp-url", "https://tsa.example.test/timestamp");
        Input(cut, "setting-pkcs11-modules", "/usr/lib/pkcs11/vendor-one.so\n/usr/lib/pkcs11/vendor-two.so");
        cut.Find("[data-testid='settings-save']").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains(
                (RuntimeConfigurationDefaults.TimestampUrlKey, "https://tsa.example.test/timestamp"),
                runtime.Writes);
            Assert.Contains(
                (RuntimeConfigurationDefaults.Pkcs11ModulesKey, "/usr/lib/pkcs11/vendor-one.so\n/usr/lib/pkcs11/vendor-two.so"),
                runtime.Writes);
            Assert.Contains("Runtime settings saved", cut.Markup);
            Assert.Contains("https://tsa.example.test/timestamp", cut.Markup);
        });
    }

    [Fact]
    public async Task CategorySidebar_PreservesUnsavedEdits_WhenSwitchingSections()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        var runtime = new RecordingRuntimeConfigurationService();
        context.Services.Add(ServiceDescriptor.Singleton<IRuntimeConfigurationService>(runtime));

        var cut = context.Render<SettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Admin — Runtime Settings", cut.Markup));

        // All four former tabs are still present as internal categories, each
        // with its icon; the horizontal MudTabs strip is gone.
        var categories = cut.FindAll(".sf-settings-nav__item");
        Assert.Equal(
            new[] { "Artifact Retention", "Token PIN", "Signing", "Authentication & MFA" },
            categories.Select(item => item.TextContent.Trim()));
        Assert.All(categories, item => Assert.NotNull(item.QuerySelector(".mud-icon-root")));
        Assert.Empty(cut.FindAll(".mud-tab"));
        Assert.Single(cut.FindAll("[data-testid='setting-never-downloaded-ttl']"));

        await cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Signing")
            .ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='setting-timestamp-url']")));

        Input(cut, "setting-timestamp-url", "https://tsa.example.test/preserved");
        Assert.False(cut.Find("[data-testid='settings-save']").HasAttribute("disabled"));

        await cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Authentication & MFA")
            .ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='setting-mfa-freshness-window']")));

        await cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Signing")
            .ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='setting-timestamp-url']")));

        var timestamp = cut.FindComponents<MudTextField<string>>()
            .Single(component => component.Instance.Label == "Timestamp authority URL (RFC 3161)");
        Assert.Equal("https://tsa.example.test/preserved", timestamp.Instance.Value);
        Assert.False(cut.Find("[data-testid='settings-save']").HasAttribute("disabled"));
    }

    private static void Input(IRenderedComponent<SettingsPage> cut, string testId, string value)
    {
        var field = cut.Find($"[data-testid='{testId}']");
        var isControl = field.TagName.Equals("input", StringComparison.OrdinalIgnoreCase)
            || field.TagName.Equals("textarea", StringComparison.OrdinalIgnoreCase);
        var control = isControl
            ? field
            : field.QuerySelector("input, textarea")
                ?? throw new InvalidOperationException($"No input control inside [data-testid='{testId}']");
        control.Input(value);
    }

    private sealed class RecordingRuntimeConfigurationService : IRuntimeConfigurationService
    {
        public RuntimeConfigurationSnapshot Current { get; private set; } = RuntimeConfigurationSnapshot.Defaults;

        public List<(string Key, string Value)> Writes { get; } = [];

        public Task<RuntimeConfigurationSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Current);

        public Task<RuntimeConfigurationChange> SetValueAsync(
            string key,
            string value,
            CancellationToken cancellationToken = default)
        {
            Writes.Add((key, value));
            Current = key switch
            {
                RuntimeConfigurationDefaults.TimestampUrlKey => Current with { TimestampUrl = value },
                RuntimeConfigurationDefaults.Pkcs11ModulesKey => Current with { Pkcs11Modules = value },
                _ => Current
            };
            return Task.FromResult(new RuntimeConfigurationChange(key, string.Empty, value, true));
        }
    }
}
