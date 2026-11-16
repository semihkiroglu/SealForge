using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Web.Services;
using System.Net;
using System.Net.Http.Json;
using TokensPage = SealForge.Web.Components.Pages.Admin.Tokens.Index;

namespace SealForge.Tests;

public sealed class TokenAutoRefreshUiContractTests
{
    [Fact]
    public async Task TokenWizard_AutoScanAddsTokenAfterTickWithoutDetectButton()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        var adminAuth = new UiAdminAuthorizationService();
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(adminAuth));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ITokenConfigurationService>(new UiTokenConfigurationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IRuntimeConfigurationService>(new UiRuntimeConfigurationService()));

        var response = EmptySlots();
        var slotsService = new WorkerTokenSlotsService(CreateSlotsClient(() => response));
        context.Services.Add(ServiceDescriptor.Singleton(slotsService));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenStatusService(
            CreateClient(UiHttpMessageHandler.ForStatus(UiTestData.DetectedToken())))));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerPinSecretService(CreateClient(), adminAuth)));

        var cut = context.Render<TokensPage>();
        await cut.Find("[data-testid='tokens-add']").ClickAsync(new MouseEventArgs());
        Assert.Empty(cut.FindAll("[data-testid='tokens-wizard-detected-list']"));
        Assert.DoesNotContain("Detect tokens", cut.Markup);

        response = SlotsWithOperableToken();
        var timers = context.Services.GetRequiredService<ManualPagePollingTimerFactory>();
        timers.Timers.Single(timer => timer.Interval == TimeSpan.FromSeconds(TokenPollingIntervals.TokenAddScanInterval)).Tick();

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll("[data-testid='tokens-wizard-detected-list']"));
            Assert.Contains("Hotplug token", cut.Markup);
        });
    }

    [Fact]
    public async Task TokenWizard_UnchangedScanDoesNotRenderAgain()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        var adminAuth = new UiAdminAuthorizationService();
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(adminAuth));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ITokenConfigurationService>(new UiTokenConfigurationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IRuntimeConfigurationService>(new UiRuntimeConfigurationService()));

        var response = SlotsWithOperableToken();
        var slotsService = new WorkerTokenSlotsService(CreateSlotsClient(() => response));
        context.Services.Add(ServiceDescriptor.Singleton(slotsService));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenStatusService(
            CreateClient(UiHttpMessageHandler.ForStatus(UiTestData.DetectedToken())))));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerPinSecretService(CreateClient(), adminAuth)));

        var cut = context.Render<TokensPage>();
        await cut.Find("[data-testid='tokens-add']").ClickAsync(new MouseEventArgs());
        var before = cut.RenderCount;
        var timers = context.Services.GetRequiredService<ManualPagePollingTimerFactory>();
        var scanTimer = timers.Timers.Single(timer => timer.Interval == TimeSpan.FromSeconds(TokenPollingIntervals.TokenAddScanInterval));
        scanTimer.Tick();

        cut.WaitForAssertion(() => Assert.Contains("Hotplug token", cut.Markup));
        Assert.Equal(before, cut.RenderCount);
    }

    [Fact]
    public async Task TokenWizard_SelectPinAndSaveFlowRemainsAvailable()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        var adminAuth = new UiAdminAuthorizationService();
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(adminAuth));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ITokenConfigurationService>(new UiTokenConfigurationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IRuntimeConfigurationService>(new UiRuntimeConfigurationService()));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenSlotsService(
            CreateSlotsClient(SlotsWithOperableToken))));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenStatusService(
            CreateClient(UiHttpMessageHandler.ForStatus(UiTestData.DetectedToken())))));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerPinSecretService(CreateClient(), adminAuth)));

        var cut = context.Render<TokensPage>();
        await cut.Find("[data-testid='tokens-add']").ClickAsync(new MouseEventArgs());
        await cut.Find("[data-testid='tokens-wizard-select']").ClickAsync(new MouseEventArgs());
        await cut.Find("[data-testid='tokens-wizard-scan-next']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='tokens-wizard-pin']"));

        await cut.Find("[data-testid='tokens-wizard-pin-next']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='tokens-wizard-summary']"));
        // The TSA has no default: the verify step collects it and warns that an
        // empty value blocks signing after the token is registered.
        Assert.Single(cut.FindAll("[data-testid='tokens-wizard-timestamp-url']"));
        Assert.Single(cut.FindAll("[data-testid='tokens-wizard-timestamp-missing']"));
        await cut.Find("[data-testid='tokens-wizard-save']").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='tokens-table-row']")));
        Assert.DoesNotContain("tokens-add-wizard", cut.Markup);
    }

    private static TokenSlotsResponse EmptySlots() => new(
        [], [], DateTimeOffset.UtcNow, PcscDiagnosticStatus.Reachable);

    private static TokenSlotsResponse SlotsWithOperableToken() => new(
        [new TokenSlotInfo(
            42,
            "Hotplug token",
            "SERIAL-HOTPLUG",
            "Test manufacturer",
            "/usr/lib/pkcs11/test.so",
            TokenSlotStatus.Operable,
            Certificates: [new TokenCertificateInfo("ABC123", "Signing certificate")])],
        [new Pkcs11LibraryInventory(
            "/usr/lib/pkcs11/test.so",
            Pkcs11LibraryLoadStatus.Loaded,
            null,
            null)],
        DateTimeOffset.UtcNow,
        PcscDiagnosticStatus.Reachable);

    private static HttpClient CreateSlotsClient(Func<TokenSlotsResponse> responseFactory)
        => CreateClient(new UiHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(responseFactory())
        }));

    private static HttpClient CreateClient()
        => CreateClient(new UiHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

    private static HttpClient CreateClient(HttpMessageHandler handler)
        => new(handler) { BaseAddress = new Uri("http://localhost/") };
}
