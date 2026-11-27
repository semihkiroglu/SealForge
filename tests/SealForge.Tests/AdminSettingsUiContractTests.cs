using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Extensions;
using SealForge.Application;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Web.Services;
using System.Net;
using System.Net.Http.Json;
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
        AddWorkerModuleCandidates(context);

        var cut = context.Render<SettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Runtime Settings", cut.Markup));

        // The internal category sidebar renders one settings section at a time.
        var signingCategory = cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Signing");
        await signingCategory.ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(TextFields(cut, "Timestamp authority URL (RFC 3161)")));

        // No TSA is injected by default; the field is editable and explains the
        // fail-closed behavior when empty.
        Assert.Single(TextFields(cut, "Additional PKCS#11 modules (one absolute .so path per line)"));
        Assert.Contains("Required. An empty value blocks signing.", cut.Markup);

        Input(cut, "Timestamp authority URL (RFC 3161)", "https://tsa.example.test/timestamp");
        Input(cut, "Additional PKCS#11 modules (one absolute .so path per line)", "/usr/lib/pkcs11/vendor-one.so\n/usr/lib/pkcs11/vendor-two.so");
        SaveButton(cut).Click();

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
        AddWorkerModuleCandidates(context);

        var cut = context.Render<SettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Runtime Settings", cut.Markup));

        // All four former tabs are still present as internal categories, each
        // with its icon; the horizontal MudTabs strip is gone.
        var categories = cut.FindAll(".sf-settings-nav__item");
        Assert.Equal(
            new[] { "Artifact Retention", "Token PIN", "Signing", "Authentication & MFA" },
            categories.Select(item => item.TextContent.Trim()));
        Assert.All(categories, item => Assert.NotNull(item.QuerySelector(".mud-icon-root")));
        Assert.Empty(cut.FindAll(".mud-tab"));
        Assert.Single(NumericFields(cut, "Never-downloaded artifact TTL (minutes)"));

        await cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Signing")
            .ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(TextFields(cut, "Timestamp authority URL (RFC 3161)")));

        Input(cut, "Timestamp authority URL (RFC 3161)", "https://tsa.example.test/preserved");
        Assert.False(SaveButton(cut).HasAttribute("disabled"));

        await cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Authentication & MFA")
            .ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(NumericFields(cut, "MFA freshness window (minutes)")));

        await cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Signing")
            .ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(TextFields(cut, "Timestamp authority URL (RFC 3161)")));

        var timestamp = cut.FindComponents<MudTextField<string>>()
            .Single(component => component.Instance.Label == "Timestamp authority URL (RFC 3161)");
        Assert.Equal("https://tsa.example.test/preserved", timestamp.Instance.GetState(x => x.Value));
        Assert.False(SaveButton(cut).HasAttribute("disabled"));
    }

    [Fact]
    public async Task SigningSettings_ListsMountedModuleCandidates_AddsSelection_AndLinksToTokens()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<IRuntimeConfigurationService>(
            new RecordingRuntimeConfigurationService()));
        AddWorkerModuleCandidates(context,
            "/usr/lib/pkcs11/vendor-one.so",
            "/usr/lib/pkcs11/vendor-two.so");

        var cut = context.Render<SettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Runtime Settings", cut.Markup));

        await cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Signing")
            .ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("button.sf-module-candidate").Count));
        Assert.Contains("Modules found under /usr/lib/pkcs11", cut.Markup);
        var tokensLink = cut.Find("a[href='/admin/tokens']");
        Assert.Contains("Tokens", tokensLink.TextContent);

        await cut.FindAll("button.sf-module-candidate")
            .Single(button => button.TextContent.Contains("vendor-one.so", StringComparison.Ordinal))
            .ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() =>
        {
            var modules = TextFields(cut, "Additional PKCS#11 modules (one absolute .so path per line)")
                .Single()
                .Instance
                .GetState(field => field.Value);
            Assert.Equal("/usr/lib/pkcs11/vendor-one.so", modules);
        });
        Assert.True(cut.FindAll("button.sf-module-candidate")
            .Single(button => button.TextContent.Contains("vendor-one.so", StringComparison.Ordinal))
            .HasAttribute("disabled"));
    }

    [Fact]
    public async Task ResetAll_LeavesTimestampAndModuleSelectionUnchanged()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<IRuntimeConfigurationService>(
            new RecordingRuntimeConfigurationService()));
        AddWorkerModuleCandidates(context);

        var cut = context.Render<SettingsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Runtime Settings", cut.Markup));

        await cut.FindAll(".sf-settings-nav__item")
            .Single(item => item.TextContent.Trim() == "Signing")
            .ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(TextFields(cut, "Timestamp authority URL (RFC 3161)")));

        const string timestampUrl = "https://tsa.example.test/keep";
        const string modules = "/usr/lib/pkcs11/vendor-one.so";
        Input(cut, "Timestamp authority URL (RFC 3161)", timestampUrl);
        Input(cut, "Additional PKCS#11 modules (one absolute .so path per line)", modules);

        await cut.FindAll("button")
            .Single(button => button.TextContent.Trim() == "Reset other settings to recommended")
            .ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() =>
        {
            var timestamp = TextFields(cut, "Timestamp authority URL (RFC 3161)")
                .Single()
                .Instance
                .GetState(field => field.Value);
            var moduleField = TextFields(cut, "Additional PKCS#11 modules (one absolute .so path per line)")
                .Single()
                .Instance
                .GetState(field => field.Value);
            Assert.Equal(timestampUrl, timestamp);
            Assert.Equal(modules, moduleField);
        });
        Assert.DoesNotContain(cut.FindAll("button"),
            button => button.TextContent.Contains("Reset additional PKCS#11 modules", StringComparison.Ordinal));
    }

    private static IEnumerable<IRenderedComponent<MudTextField<string>>> TextFields(
        IRenderedComponent<SettingsPage> cut,
        string label)
        => cut.FindComponents<MudTextField<string>>()
            .Where(component => component.Instance.Label == label);

    private static IEnumerable<IRenderedComponent<MudNumericField<int>>> NumericFields(
        IRenderedComponent<SettingsPage> cut,
        string label)
        => cut.FindComponents<MudNumericField<int>>()
            .Where(component => component.Instance.Label == label);

    private static AngleSharp.Dom.IElement SaveButton(IRenderedComponent<SettingsPage> cut)
        => cut.FindAll("button").Single(button => button.TextContent.TrimStart().StartsWith("Save", StringComparison.Ordinal));

    private static void Input(IRenderedComponent<SettingsPage> cut, string label, string value)
        => TextFields(cut, label).Single().Find("input, textarea").Input(value);

    private static void AddWorkerModuleCandidates(BunitContext context, params string[] candidates)
    {
        var handler = new UiHttpMessageHandler(request =>
            request.RequestUri?.AbsolutePath == "/api/v1/pkcs11-module-candidates"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new Pkcs11ModuleCandidatesResponse(
                        candidates,
                        DateTimeOffset.UtcNow))
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenSlotsService(
            new HttpClient(handler)
            {
                BaseAddress = new Uri("http://worker.test/")
            })));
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
