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
    public async Task TokenWizard_AutoScanAddsTokenAfterTick()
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
        await cut.FindAll("button").Single(button => button.TextContent.Contains("Add Token")).ClickAsync(new MouseEventArgs());
        Assert.Empty(cut.FindAll(".sf-token-wizard-detected"));
        cut.WaitForAssertion(() => Assert.Contains("no usable token slot", cut.Markup), TimeSpan.FromSeconds(10));

        response = SlotsWithOperableToken();
        var timers = context.Services.GetRequiredService<ManualPagePollingTimerFactory>();
        timers.Timers.Single(timer => timer.Interval == TimeSpan.FromSeconds(TokenPollingIntervals.TokenAddScanInterval)).Tick();

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".sf-token-wizard-detected"));
            Assert.Contains("Hotplug token", cut.Markup);
        }, TimeSpan.FromSeconds(10));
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
        await cut.FindAll("button").Single(button => button.TextContent.Contains("Add Token")).ClickAsync(new MouseEventArgs());
        await cut.Find(".sf-token-wizard-select").ClickAsync(new MouseEventArgs());
        await cut.Find(".sf-token-wizard-scan-next").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("#token-wizard-pin-input"));

        await cut.Find(".sf-token-wizard-pin-next").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll(".sf-token-wizard-summary"));
        await cut.Find(".sf-token-wizard-save").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".sf-token-row")));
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
