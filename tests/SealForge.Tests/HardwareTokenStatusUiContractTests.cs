using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Web.Components.Pages.Admin;
using SealForge.Web.Components.Pages.Admin.Health;
using SealForge.Web.Services;
using TokensPage = SealForge.Web.Components.Pages.Admin.Tokens.Index;

namespace SealForge.Tests;

public sealed class HardwareTokenStatusUiContractTests
{
    [Fact]
    public async Task HardwareTokenStatusCard_ContainsContract()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var adminAuth = new UiAdminAuthorizationService();
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(adminAuth));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        var tokenService = new WorkerTokenStatusService(
            CreateClient(UiHttpMessageHandler.ForStatus(UiTestData.DetectedToken())));
        context.Services.Add(ServiceDescriptor.Singleton(tokenService));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerPinSecretService(CreateClient(), adminAuth)));

        var cut = context.Render<HardwareTokenStatusCard>();
        cut.WaitForAssertion(() => Assert.Contains("Hardware Token Status", cut.Markup));

        Assert.Contains("Token label", cut.Markup);
        Assert.Contains("Serial number", cut.Markup);
        Assert.Contains("Certificate thumbprint match", cut.Markup);
        Assert.Contains("✅ Match", cut.Markup);
        Assert.DoesNotContain("❌ Mismatch", cut.Markup);
        Assert.Contains("Token PIN configuration", cut.Markup);
        Assert.Contains("Save encrypted PIN", cut.Markup);

        await using var unavailableContext = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(unavailableContext, isAdmin: true);
        var unavailableAdminAuth = new UiAdminAuthorizationService();
        unavailableContext.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(unavailableAdminAuth));
        unavailableContext.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        unavailableContext.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenStatusService(
            CreateClient(UiHttpMessageHandler.ForStatus(HardwareTokenStatusResponse.Unavailable("No token found."))))));
        unavailableContext.Services.Add(ServiceDescriptor.Singleton(new WorkerPinSecretService(
            CreateClient(), unavailableAdminAuth)));
        var unavailableCut = unavailableContext.Render<HardwareTokenStatusCard>();
        unavailableCut.WaitForAssertion(() => Assert.Contains("No token found.", unavailableCut.Markup));
    }

    [Fact]
    public void WorkerProgram_MapsTokenStatusEndpoint()
    {
        var program = File.ReadAllText(FindRepoFile(
            "src", "SealForge.Worker.Jsign", "Program.cs"));

        Assert.Contains("/api/v1/token-status", program);
        Assert.Contains("HardwareTokenStatusProbe", program);
    }

    [Fact]
    public async Task AdminHealthTokenModal_UsesStructuredStatesAndRequiredRows()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        var rows = new List<DetailItem>
        {
            new("Signing readiness", "Ready"),
            new("PKCS#11 module", "Loaded"),
            new("PKCS#11 module path", "/usr/lib/pkcs11/module.so", "Read-only — set at deploy time"),
            new("Token", "Detected"),
            new("Token label", "Test token"),
            new("Token serial", "SERIAL-001"),
            new("Certificate thumbprint configuration", "Match"),
            new("PIN secret", "Configured"),
            new("Timestamp URL", "https://tsa.example", "Read-only — set at deploy time"),
            new("Locked key access", "1 locked"),
            new("Last checked", "just now")
        };

        var provider = context.Render<MudDialogProvider>();
        var parameters = new DialogParameters<HealthCardDetailsDialog>
        {
            { component => component.CardType, "token" },
            { component => component.Title, "Token" },
            { component => component.StatusLabel, "Healthy" },
            { component => component.StatusColor, Color.Success },
            { component => component.DetailItems, rows },
            { component => component.LockedInstances, [new LockedInstanceDetail("worker-1", "just now")] }
        };
        await context.Services.GetRequiredService<IDialogService>()
            .ShowAsync<HealthCardDetailsDialog>("Token", parameters);
        provider.WaitForAssertion(() => Assert.Contains("Signing readiness", provider.Markup));

        foreach (var row in rows)
            Assert.Contains(row.Label, provider.Markup);
        Assert.Contains("Read-only — set at deploy time", provider.Markup);
        Assert.Contains("health-token-locked-instances", provider.Markup);
        Assert.DoesNotContain("Jsign", provider.Markup);
        Assert.DoesNotContain("Signing certificate", provider.Markup);
    }

    [Fact]
    public async Task HealthDetailsDialog_RendersSecondaryReasonsAndLockedInstances()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        var provider = context.Render<MudDialogProvider>();
        var parameters = new DialogParameters<HealthCardDetailsDialog>
        {
            { component => component.CardType, "token" },
            { component => component.Title, "Token" },
            { component => component.StatusLabel, "Warning" },
            { component => component.StatusColor, Color.Warning },
            { component => component.DetailItems,
                [new DetailItem("PIN secret", "Unavailable", "Worker did not return a PIN state.")] },
            { component => component.LockedInstances,
                [new LockedInstanceDetail("worker-a", "2026-08-08 10:00 UTC")] }
        };
        await context.Services.GetRequiredService<IDialogService>()
            .ShowAsync<HealthCardDetailsDialog>("Token", parameters);
        provider.WaitForAssertion(() => Assert.Contains("Worker did not return a PIN state.", provider.Markup));

        Assert.Contains("Locked key access details", provider.Markup);
        Assert.Contains("worker-a", provider.Markup);
        Assert.Contains("2026-08-08 10:00 UTC", provider.Markup);
    }

    [Fact]
    public async Task TokensPage_AlwaysRendersSingleTokenAddButtonAndFiveStepWizard()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        UiRenderTestHelpers.AddDatabase(context);
        var adminAuth = new UiAdminAuthorizationService();
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(adminAuth));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ITokenConfigurationService>(new UiTokenConfigurationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IRuntimeConfigurationService>(new UiRuntimeConfigurationService()));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenSlotsService(CreateClient())));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerTokenStatusService(CreateClient())));
        context.Services.Add(ServiceDescriptor.Singleton(new WorkerPinSecretService(CreateClient(), adminAuth)));

        var cut = context.Render<TokensPage>();
        Assert.Single(cut.FindAll("[data-testid='tokens-add']"));
        Assert.Contains("Add Token", cut.Markup);

        await cut.Find("[data-testid='tokens-add']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("tokens-wizard-connect-guide", cut.Markup));

        foreach (var step in new[] { "Connect", "Detect", "Select", "PIN", "Verify &amp; Save" })
            Assert.Contains(step, cut.Markup);
        Assert.Contains("PKCS#11", cut.Markup);
        Assert.Contains("PKCS11_MODULE", cut.Markup);
        Assert.Contains("./pkcs11/", cut.Markup);
        Assert.Contains("pcscd", cut.Markup);
        Assert.Contains("tokens-wizard-detect", cut.Markup);
        Assert.DoesNotContain("CanRenderAddTokenButton", cut.Markup);
    }

    private static HttpClient CreateClient(HttpMessageHandler? handler = null)
        => new(handler ?? new UiHttpMessageHandler()) { BaseAddress = new Uri("http://localhost/") };


    private static string FindRepoFile(params string[] parts)
    {
        var root = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));
        return Path.Combine(new[] { root }.Concat(parts).ToArray());
    }
}
