using System.Collections;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;
using SealForge.Web.HealthChecks;
using SealForge.Web.Services;
using HealthPage = SealForge.Web.Components.Pages.Admin.Health.Index;
using DashboardPage = SealForge.Web.Components.Pages.Dashboard;

namespace SealForge.Tests;

/// <summary>
/// Health dashboard UI contracts: warning loading/error states, per-card
/// descriptions, the responsive equal-height card layout, and the Dashboard's
/// fixed number of statistics queries.
/// </summary>
public sealed class HealthDashboardUiTests
{
    private static readonly Guid CurrentUserId =
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    // ── Health warnings: loading and failure states ───────────

    [Fact]
    public async Task HealthWarnings_ShowsLoadingPlaceholderUntilServiceCompletes()
    {
        var snapshotService = await CreateSnapshotServiceAsync(UiTestData.DetectedToken());
        var warningService = new ControlledHealthWarningService();

        await using var context = CreateHealthPageContext(snapshotService, warningService);
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll("[data-testid='health-warning-loading']"));
            Assert.Contains("Loading health warnings", cut.Markup);
            Assert.NotEmpty(cut.FindAll(".mud-progress-linear"));
        });

        warningService.Complete(new HealthWarning
        {
            Code = "TOKEN_STATUS_UNAVAILABLE",
            Message = "Token status could not be read.",
            Severity = HealthWarningSeverity.Warning
        });

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("TOKEN_STATUS_UNAVAILABLE", cut.Markup);
            Assert.Empty(cut.FindAll("[data-testid='health-warning-loading']"));
        });
    }

    [Fact]
    public async Task HealthWarnings_FailureShowsErrorAndRetryReloads()
    {
        var snapshotService = await CreateSnapshotServiceAsync(UiTestData.DetectedToken());
        var warningService = new FlakyHealthWarningService();

        await using var context = CreateHealthPageContext(snapshotService, warningService);
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll("[data-testid='health-warning-error']"));
            Assert.Contains("Health warnings could not be loaded", cut.Markup);
            Assert.NotEmpty(cut.FindAll("[data-testid='health-warning-retry']"));
        });

        cut.Find("[data-testid='health-warning-retry']").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, warningService.Calls);
            Assert.Contains("TOKEN_STATUS_UNAVAILABLE", cut.Markup);
            Assert.Empty(cut.FindAll("[data-testid='health-warning-error']"));
        });
    }

    // ── Per-card descriptions ────────────────────────────────

    [Fact]
    public async Task HealthCards_DescribeTheirOwnSubsystemNotTheToken()
    {
        var status = UiTestData.DetectedToken() with
        {
            Status = HardwareTokenStatus.NotDetected,
            TokenDetected = false,
            TokenLabel = null,
            TokenSerialNumber = null,
            Message = "No token present",
            ToolsReady = true,
            Tools = new ToolsStatus(JsignAvailable: true, VerificationAvailable: true),
            TimestampReachable = true,
            TimestampUrl = "https://tsa.example.test",
            Pkcs11Module = new Pkcs11ModuleStatus(Pkcs11ModuleState.Loaded, null, null),
            Token = new HardwareTokenDetails(
                HardwareTokenState.NoTokenPresent, null, null, "No token present"),
            SigningReadiness = new SigningReadinessStatus(
                SigningReadinessState.Blocked, "TOKEN_MISSING", "No token present")
        };
        var slots = new TokenSlotsResponse(
            Tokens: [],
            LoadedLibraries:
            [
                new Pkcs11LibraryInventory(
                    "/usr/lib/pkcs11/opensc-pkcs11.so",
                    Pkcs11LibraryLoadStatus.Loaded,
                    null,
                    null),
                new Pkcs11LibraryInventory(
                    "/usr/lib/pkcs11/broken.so",
                    Pkcs11LibraryLoadStatus.LoadFailed,
                    Pkcs11ModuleFailureCode.UnknownLoadFailure,
                    "PKCS#11 module initialization failed.")
            ],
            CheckedAtUtc: DateTimeOffset.UtcNow,
            PcscDiagnostic: PcscDiagnosticStatus.Reachable);

        var snapshotService = await CreateSnapshotServiceAsync(status, slots);
        await using var context = CreateHealthPageContext(
            snapshotService,
            new UiHealthWarningService());
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
            Assert.NotEmpty(cut.FindAll("[data-testid='health-card-tools']")));

        const string tokenNote = "Signing token is not available.";
        var tokenCard = Description(cut, "health-card-token");
        var certificateCard = Description(cut, "health-card-signing-cert");
        var toolsCard = Description(cut, "health-card-tools");
        var modulesCard = Description(cut, "health-card-pkcs11-modules");
        var tsaCard = Description(cut, "health-card-tsa");

        // The token card keeps the composite token-health description.
        Assert.Contains(tokenNote, tokenCard);

        // Each specialist card derives its note from its own source.
        Assert.Contains("Certificate health is not reported", certificateCard);
        Assert.DoesNotContain(tokenNote, certificateCard);

        Assert.Contains("Jsign and verification tools are ready", toolsCard);
        Assert.DoesNotContain(tokenNote, toolsCard);

        Assert.Contains("1 of 2 modules loaded", modulesCard);
        Assert.Contains("1 failed", modulesCard);
        Assert.Contains("UnknownLoadFailure", modulesCard);
        Assert.DoesNotContain(tokenNote, modulesCard);

        Assert.Contains("Timestamp authority is reachable", tsaCard);
        Assert.DoesNotContain(tokenNote, tsaCard);
    }

    // ── Responsive stable layout contract ────────────────────

    [Fact]
    public async Task HealthCards_UseEqualHeightLayoutAndBreakpointScopedColumns()
    {
        var status = UiTestData.DetectedToken();
        var snapshotService = await CreateSnapshotServiceAsync(
            status,
            new TokenSlotsResponse(
                Tokens: [],
                LoadedLibraries:
                [
                    new Pkcs11LibraryInventory(
                        "/usr/lib/pkcs11/opensc-pkcs11.so",
                        Pkcs11LibraryLoadStatus.Loaded,
                        null,
                        null)
                ],
                CheckedAtUtc: DateTimeOffset.UtcNow,
                PcscDiagnostic: PcscDiagnosticStatus.Reachable));
        await using var context = CreateHealthPageContext(
            snapshotService,
            new UiHealthWarningService());
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
            Assert.NotEmpty(cut.FindAll("[data-testid='health-card-trust-bundle']")));

        var cards = cut.FindAll("[data-testid^='health-card-']");
        Assert.Equal(10, cards.Count);
        Assert.All(cards, card => Assert.Contains("sf-health-card--equal", card.ClassName));

        var css = File.ReadAllText(WebFile("Components/Pages/Admin/Health/Index.razor.css"));
        Assert.Contains(".sf-health-page ::deep .sf-health-grid > .mud-grid-item", css);
        Assert.Contains("flex: 0 0 100%", css);

        // This guards the responsive rules only; computed widths/heights and
        // clipping are proven by the headless-Chromium geometry evidence.
        var media = ReadMediaBlocks(css);
        var small = Assert.Single(media, block => block.Condition == "(min-width: 600px)");
        Assert.Contains("flex: 0 0 50%", small.Body);
        Assert.Contains("white-space: nowrap", css);
        Assert.Contains("margin-left: auto", css);

        // Four-up holds between 960 and 1279; five-up (20%) is only allowed from
        // 1280 so 1366 FHD-width cards keep readable descriptions.
        var medium = Assert.Single(media, block => block.Condition == "(min-width: 960px)");
        Assert.Contains("flex: 0 0 25%", medium.Body);
        Assert.DoesNotContain("flex: 0 0 20%", medium.Body);

        var wide = Assert.Single(media, block => block.Condition == "(min-width: 1280px)");
        Assert.Contains("flex: 0 0 20%", wide.Body);

        // Descriptions render in full: clamping is what hid copy at 960.
        Assert.DoesNotContain("-webkit-line-clamp", css);
        Assert.DoesNotContain("display: -webkit-box", css);
        Assert.DoesNotContain("overflow: hidden", css);
    }

    // ── Card badge correctness ───────────────────────────────

    [Fact]
    public async Task HealthCards_SigningCertificatesBadgeIsNeutralNotReported()
    {
        var snapshotService = await CreateSnapshotServiceAsync(UiTestData.DetectedToken());
        await using var context = CreateHealthPageContext(
            snapshotService,
            new UiHealthWarningService());
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
            Assert.NotEmpty(cut.FindAll("[data-testid='health-card-signing-cert']")));

        var card = cut.Find("[data-testid='health-card-signing-cert']");
        Assert.Equal("Not reported", CardBadge(cut, "health-card-signing-cert"));
        Assert.Contains("sf-health-card--neutral", card.ClassName);
        Assert.DoesNotContain("sf-health-card--healthy", card.ClassName);
        Assert.Contains("Certificate health is not reported", card.TextContent);
    }

    [Fact]
    public async Task HealthCards_SigningCertificatesDialogUsesNeutralStatus()
    {
        var snapshotService = await CreateSnapshotServiceAsync(UiTestData.DetectedToken());
        await using var context = CreateHealthPageContext(
            snapshotService,
            new UiHealthWarningService());
        var provider = context.Render<MudDialogProvider>();
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
            Assert.NotEmpty(cut.FindAll("[data-testid='health-card-signing-cert']")));
        await cut.Find("[data-testid='health-card-signing-cert'] .sf-health-card__body")
            .ClickAsync(new MouseEventArgs());

        provider.WaitForAssertion(() => Assert.Contains("Signing certificates", provider.Markup));
        var dialog = provider.Find(".sf-health-details-dialog");
        Assert.Equal("Not reported", dialog.QuerySelector(".mud-chip")!.TextContent.Trim());
        Assert.DoesNotContain("Healthy", dialog.QuerySelector(".mud-chip")!.TextContent);
    }

    [Fact]
    public async Task HealthCards_TsaDegradedFallbackReportsNotReported()
    {
        var snapshotService = await CreateUnavailableSnapshotServiceAsync();
        await using var context = CreateHealthPageContext(
            snapshotService,
            new UiHealthWarningService());
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
            Assert.NotEmpty(cut.FindAll("[data-testid='health-card-tsa']")));

        var tsa = cut.Find("[data-testid='health-card-tsa']");
        Assert.Equal("Not reported", CardValue(cut, "health-card-tsa"));
        Assert.Equal("Not reported", CardBadge(cut, "health-card-tsa"));
        Assert.Contains("Timestamp authority status was not reported", tsa.TextContent);
        Assert.DoesNotContain("not configured", tsa.TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unreachable", tsa.TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sf-health-card--healthy", tsa.ClassName);

        // Degraded fallback omits the inventory keys too; those cards must say
        // "not reported" rather than inventing a configured-but-broken state.
        Assert.Contains(
            "Signing tools reported not ready",
            cut.Find("[data-testid='health-card-tools']").TextContent);
        Assert.Contains(
            "Module discovery was not reported",
            cut.Find("[data-testid='health-card-pkcs11-modules']").TextContent);
    }

    [Fact]
    public async Task HealthCards_TsaExplicitlyEmptyIsNotConfigured()
    {
        var snapshotService = await CreateSnapshotServiceAsync(
            UiTestData.DetectedToken() with
            {
                TimestampUrl = "",
                TimestampReachable = false
            });
        await using var context = CreateHealthPageContext(
            snapshotService,
            new UiHealthWarningService());
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
            Assert.NotEmpty(cut.FindAll("[data-testid='health-card-tsa']")));

        var tsa = cut.Find("[data-testid='health-card-tsa']");
        Assert.Equal("Not configured", CardValue(cut, "health-card-tsa"));
        Assert.Equal("Not configured", CardBadge(cut, "health-card-tsa"));
        Assert.Contains("Timestamp authority is not configured", tsa.TextContent);
        Assert.DoesNotContain("unreachable", tsa.TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("without reporting", tsa.TextContent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HealthCards_TsaConfiguredButUnreachableIsUnreachable()
    {
        var snapshotService = await CreateSnapshotServiceAsync(
            UiTestData.DetectedToken() with
            {
                TimestampUrl = "https://tsa.example.test",
                TimestampReachable = false
            });
        await using var context = CreateHealthPageContext(
            snapshotService,
            new UiHealthWarningService());
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
            Assert.NotEmpty(cut.FindAll("[data-testid='health-card-tsa']")));

        Assert.Equal("Unreachable", CardValue(cut, "health-card-tsa"));
        Assert.Equal("Unreachable", CardBadge(cut, "health-card-tsa"));
        Assert.Contains(
            "Timestamp authority is unreachable",
            cut.Find("[data-testid='health-card-tsa']").TextContent);
    }

    // ── Warning load lifecycle and ordering ──────────────────

    [Fact]
    public async Task HealthPage_StartsPollingWhileWarningsArePending()
    {
        var snapshotService = await CreateSnapshotServiceAsync(UiTestData.DetectedToken());
        var warningService = new ControlledHealthWarningService();

        await using var context = CreateHealthPageContext(snapshotService, warningService);
        var timers = context.Services.GetRequiredService<ManualPagePollingTimerFactory>();
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll("[data-testid='health-card-postgres']"));
            Assert.NotEmpty(cut.FindAll("[data-testid='health-warning-loading']"));

            var refresh = cut.Find("[data-testid='health-refresh']");
            Assert.False(refresh.HasAttribute("disabled"));
            Assert.DoesNotContain("Refreshing", refresh.TextContent);
        });

        Assert.Single(timers.Timers);
    }

    [Fact]
    public async Task HealthPage_HealthFailureSurvivesWarningSuccess()
    {
        var snapshotService = new HealthSnapshotService(
            new FailingHealthCheckService(),
            NullLogger<HealthSnapshotService>.Instance);

        await using var context = CreateHealthPageContext(
            snapshotService,
            new UiHealthWarningService());
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Health data could not be loaded", cut.Markup);
            Assert.Contains("No health warnings", cut.Markup);
        });
    }

    [Fact]
    public async Task HealthPage_RetryClearsErrorBeforeWarningReload()
    {
        var snapshotService = await CreateSnapshotServiceAsync(UiTestData.DetectedToken());
        var warningService = new FailThenControlledWarningService();

        await using var context = CreateHealthPageContext(snapshotService, warningService);
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() =>
            Assert.NotEmpty(cut.FindAll("[data-testid='health-warning-error']")));

        cut.Find("[data-testid='health-warning-retry']").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[data-testid='health-warning-error']"));
            Assert.NotEmpty(cut.FindAll("[data-testid='health-warning-loading']"));
        });

        warningService.CompleteRetry(new HealthWarning
        {
            Code = "TOKEN_STATUS_UNAVAILABLE",
            Message = "Token status could not be read.",
            Severity = HealthWarningSeverity.Warning
        });

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("TOKEN_STATUS_UNAVAILABLE", cut.Markup);
            Assert.Empty(cut.FindAll("[data-testid='health-warning-loading']"));
        });
    }

    [Fact]
    public async Task HealthPage_OverlappingWarningLoadsKeepNewestResult()
    {
        var snapshotService = await CreateSnapshotServiceAsync(UiTestData.DetectedToken());
        var warningService = new SequencedHealthWarningService();

        await using var context = CreateHealthPageContext(snapshotService, warningService);
        var cut = context.Render<HealthPage>();

        cut.WaitForAssertion(() => Assert.Contains("No health warnings", cut.Markup));

        // Two refresh-triggered loads overlap. The newer request completes first;
        // the older response must not overwrite it when it arrives late.
        var loadWarnings = typeof(HealthPage).GetMethod(
            "LoadWarningsAsync",
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("LoadWarningsAsync was not found.");
        var older = (Task<bool>)loadWarnings.Invoke(cut.Instance, null)!;
        var newer = (Task<bool>)loadWarnings.Invoke(cut.Instance, null)!;

        warningService.CompleteControlled(3, Warning("NEWEST_WARNING"));
        warningService.CompleteControlled(2, Warning("STALE_WARNING"));

        await Task.WhenAll(older, newer);
        cut.Render();

        Assert.Contains("NEWEST_WARNING", cut.Markup);
        Assert.DoesNotContain("STALE_WARNING", cut.Markup);
        Assert.Equal(1, warningService.MaxActiveLoads);
    }

    // ── Dashboard statistics ─────────────────────────────────

    [Fact]
    public async Task DashboardStatistics_CountersMatchPreviousSemanticsWithOneAggregatePerScope()
    {
        var options = NewDatabaseOptions();
        await SeedStatisticsJobsAsync(options);

        using var db = new SealForgeDbContext(options);
        var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
        var (personal, personalCounter) = await LoadScopeStatisticsAsync(
            db.SigningJobs.AsNoTracking().Where(job => job.UserId == CurrentUserId),
            cutoff);

        Assert.Equal(8, Read(personal, "TotalJobs"));
        Assert.Equal(1, Read(personal, "ReadyJobs"));
        Assert.Equal(3, Read(personal, "InProgressJobs"));
        Assert.Equal(2, Read(personal, "FailedJobs"));
        Assert.Equal(2, Read(personal, "ExpiredCancelledJobs"));
        Assert.Equal(8, Read(personal, "Last24HourJobs"));
        Assert.Equal(1, personalCounter.Executions);
        AssertSingleConstantGroupBy(personalCounter.Expressions);

        var (systemWide, systemCounter) = await LoadScopeStatisticsAsync(
            db.SigningJobs.AsNoTracking(),
            cutoff);

        Assert.Equal(10, Read(systemWide, "TotalJobs"));
        Assert.Equal(2, Read(systemWide, "ReadyJobs"));
        Assert.Equal(4, Read(systemWide, "InProgressJobs"));
        Assert.Equal(2, Read(systemWide, "FailedJobs"));
        Assert.Equal(2, Read(systemWide, "ExpiredCancelledJobs"));
        Assert.Equal(9, Read(systemWide, "Last24HourJobs"));
        Assert.Equal(1, systemCounter.Executions);
        AssertSingleConstantGroupBy(systemCounter.Expressions);
        Assert.Equal(2, personalCounter.Executions + systemCounter.Executions);
    }

    [Fact]
    public async Task DashboardStatistics_UnknownLegacyStatusCountsOnlyInTotal()
    {
        var options = NewDatabaseOptions();
        await using (var seed = new SealForgeDbContext(options))
        {
            var job = ReadyJob("legacy-status", CurrentUserId);
            SetStatus(job, (SigningJobStatus)999);
            seed.SigningJobs.Add(job);
            await seed.SaveChangesAsync();
        }

        await using var db = new SealForgeDbContext(options);
        var (statistics, counter) = await LoadScopeStatisticsAsync(
            db.SigningJobs.AsNoTracking(),
            DateTimeOffset.UtcNow.AddHours(-24));

        // Unknown/NULL legacy status values must never be parsed into the enum;
        // they contribute to Total and to nothing else, matching the old CountAsync
        // predicates.
        Assert.Equal(1, Read(statistics, "TotalJobs"));
        Assert.Equal(0, Read(statistics, "ReadyJobs"));
        Assert.Equal(0, Read(statistics, "InProgressJobs"));
        Assert.Equal(0, Read(statistics, "FailedJobs"));
        Assert.Equal(0, Read(statistics, "ExpiredCancelledJobs"));
        Assert.Equal(1, Read(statistics, "Last24HourJobs"));
        Assert.Equal(1, counter.Executions);
        AssertSingleConstantGroupBy(counter.Expressions);
    }

    [Fact]
    public async Task DashboardStatistics_EmptyScopeReturnsZeroCountersInOneQuery()
    {
        var options = NewDatabaseOptions();
        await using var db = new SealForgeDbContext(options);
        var (statistics, counter) = await LoadScopeStatisticsAsync(
            db.SigningJobs.AsNoTracking(),
            DateTimeOffset.UtcNow.AddHours(-24));

        Assert.Equal(0, Read(statistics, "TotalJobs"));
        Assert.Equal(0, Read(statistics, "ReadyJobs"));
        Assert.Equal(0, Read(statistics, "InProgressJobs"));
        Assert.Equal(0, Read(statistics, "FailedJobs"));
        Assert.Equal(0, Read(statistics, "ExpiredCancelledJobs"));
        Assert.Equal(0, Read(statistics, "Last24HourJobs"));
        Assert.Equal(1, counter.Executions);
        AssertSingleConstantGroupBy(counter.Expressions);
    }

    [Fact]
    public async Task DashboardStatistics_RendersPersonalAndSystemCounters()
    {
        await using var context = CreateDashboardContext();
        var options = UiRenderTestHelpers.AddDatabase(context);
        await SeedStatisticsJobsAsync(options);
        RegisterDashboardServices(context);

        var cut = context.Render<DashboardPage>();
        cut.WaitForAssertion(() =>
            Assert.Contains("dashboard-stat-system-total", cut.Markup));

        Assert.Equal("8", Value(cut, "dashboard-stat-total"));
        Assert.Equal("3", Value(cut, "dashboard-stat-progress"));
        Assert.Equal("1", Value(cut, "dashboard-stat-ready"));
        Assert.Equal("2", Value(cut, "dashboard-stat-failed"));
        Assert.Equal("2", Value(cut, "dashboard-stat-expired"));
        Assert.Equal("10", Value(cut, "dashboard-stat-system-total"));
        Assert.Equal("4", Value(cut, "dashboard-stat-system-progress"));
        Assert.Equal("2", Value(cut, "dashboard-stat-system-ready"));
    }

    [Fact]
    public async Task DashboardStatistics_KeepsErrorStateAndLoadingMarkup()
    {
        var source = File.ReadAllText(WebFile("Components/Pages/Dashboard.razor"));
        Assert.Contains("else if (_statistics is null)", source);
        Assert.Contains("MudProgressLinear", source);
        Assert.Contains("Dashboard statistics are currently unavailable", source);

        // A principal without a user id makes the statistics load fail; the
        // existing error alert must still render.
        await using var context = CreateDashboardContext();
        UiRenderTestHelpers.AddDatabase(context);
        RegisterDashboardServices(context);
        var authorization = context.AddAuthorization();
        authorization.SetAuthorized("Interactive User");
        authorization.SetPolicies(AuthConstants.InteractiveUserPolicy);

        var cut = context.Render<DashboardPage>();
        cut.WaitForAssertion(() =>
            Assert.Contains("Dashboard statistics are currently unavailable", cut.Markup));
    }

    // ── Helpers ──────────────────────────────────────────────

    private static BunitContext CreateHealthPageContext(
        HealthSnapshotService snapshotService,
        IHealthWarningService warningService)
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        context.Services.AddLogging();
        context.Services.AddSingleton(snapshotService);
        context.Services.AddSingleton(warningService);
        context.Services.AddSingleton<ITlsCertificateMetadataService>(
            new UiTlsCertificateMetadataService());
        return context;
    }

    private static BunitContext CreateDashboardContext()
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        return context;
    }

    private static void RegisterDashboardServices(BunitContext context)
    {
        context.Services.AddSingleton(new WorkerTokenStatusService(new HttpClient(
            UiHttpMessageHandler.ForStatus(HardwareTokenStatusResponse.Unavailable("Worker unavailable.")))
        {
            BaseAddress = new Uri("http://localhost/")
        }));
        context.Services.AddSingleton<ILogger<DashboardPage>>(
            NullLogger<DashboardPage>.Instance);
    }

    private static async Task<HealthSnapshotService> CreateSnapshotServiceAsync(
        HardwareTokenStatusResponse status,
        TokenSlotsResponse? slots = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Worker:StatusApiUrl"] = "http://worker.test/"
            })
            .Build());
        services.AddHttpClient("WorkerTokenHealth")
            .ConfigurePrimaryHttpMessageHandler(() => new StatusSlotsHandler(status, slots));
        services.AddHealthChecks()
            .AddCheck<WorkerTokenHealthCheck>("token-health", failureStatus: HealthStatus.Degraded);

        var provider = services.BuildServiceProvider();
        var snapshotService = new HealthSnapshotService(
            provider.GetRequiredService<HealthCheckService>(),
            provider.GetRequiredService<ILogger<HealthSnapshotService>>());
        await snapshotService.RefreshNowAsync(CancellationToken.None);
        return snapshotService;
    }

    private static async Task<HealthSnapshotService> CreateUnavailableSnapshotServiceAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Worker:StatusApiUrl"] = "http://worker.test/"
            })
            .Build());
        services.AddHttpClient("WorkerTokenHealth")
            .ConfigurePrimaryHttpMessageHandler(() => new UnavailableStatusHandler());
        services.AddHealthChecks()
            .AddCheck<WorkerTokenHealthCheck>("token-health", failureStatus: HealthStatus.Degraded);

        var provider = services.BuildServiceProvider();
        var snapshotService = new HealthSnapshotService(
            provider.GetRequiredService<HealthCheckService>(),
            provider.GetRequiredService<ILogger<HealthSnapshotService>>());
        await snapshotService.RefreshNowAsync(CancellationToken.None);
        return snapshotService;
    }

    private static DbContextOptions<SealForgeDbContext> NewDatabaseOptions() =>
        new DbContextOptionsBuilder<SealForgeDbContext>()
            .UseInMemoryDatabase($"health-dashboard-ui-{Guid.NewGuid():N}")
            .Options;

    private static async Task SeedStatisticsJobsAsync(
        DbContextOptions<SealForgeDbContext> options)
    {
        var otherUserId = Guid.NewGuid();
        var recent = new[]
        {
            Job("queued", CurrentUserId, job => job.Enqueue()),
            Job("processing", CurrentUserId, job =>
            {
                job.Enqueue();
                job.StartProcessing();
            }),
            Job("awaiting", CurrentUserId, job =>
            {
                job.Enqueue();
                job.AwaitAdminApproval("PIN required.");
            }),
            ReadyJob("ready", CurrentUserId),
            Job("failed", CurrentUserId, job =>
            {
                job.Enqueue();
                job.StartProcessing();
                job.RecordSignFailure("signing failed");
            }),
            Job("blocked", CurrentUserId, job =>
            {
                job.Enqueue();
                job.BlockByTokenState();
            }),
            Job("cancelled", CurrentUserId, job => job.Cancel()),
            ExpiredJob("expired", CurrentUserId),
            Job("other-created", otherUserId, null)
        };
        var old = ReadyJob("other-ready-old", otherUserId);
        SetCreatedAt(old, DateTimeOffset.UtcNow.AddHours(-25));

        await using var db = new SealForgeDbContext(options);
        db.SigningJobs.AddRange(recent);
        db.SigningJobs.Add(old);
        await db.SaveChangesAsync();
    }

    private static SigningJob Job(
        string id,
        Guid? userId,
        Action<SigningJob>? transition)
    {
        var job = new SigningJob(id, $"{id}.exe", ArtifactType.Exe);
        if (userId.HasValue)
            job.AssignToUser(userId.Value);
        transition?.Invoke(job);
        return job;
    }

    private static SigningJob ReadyJob(string id, Guid? userId) => Job(id, userId, job =>
    {
        job.Enqueue();
        job.StartProcessing();
        job.RecordSignSuccess();
        job.RecordTimestampSuccess();
        job.RecordVerifySuccess();
        job.MarkReadyForDownload($"{id}-artifact");
    });

    private static SigningJob ExpiredJob(string id, Guid? userId)
    {
        var job = ReadyJob(id, userId);
        job.Expire();
        return job;
    }

    private static void SetCreatedAt(SigningJob job, DateTimeOffset createdAt) =>
        typeof(SigningJob).GetProperty(nameof(SigningJob.CreatedAt))!
            .GetSetMethod(nonPublic: true)!
            .Invoke(job, [createdAt]);

    private static void SetStatus(SigningJob job, SigningJobStatus status) =>
        typeof(SigningJob).GetProperty(nameof(SigningJob.Status))!
            .GetSetMethod(nonPublic: true)!
            .Invoke(job, [status]);

    private static async Task<(object Statistics, QueryExecutionCounter Counter)> LoadScopeStatisticsAsync(
        IQueryable<SigningJob> jobs,
        DateTimeOffset cutoff)
    {
        var counter = new QueryExecutionCounter();
        var counted = new CountingQueryable<SigningJob>(jobs, counter);
        var method = typeof(DashboardPage).GetMethod(
            "LoadScopeStatisticsAsync",
            BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("LoadScopeStatisticsAsync was not found.");
        var task = (Task)method.Invoke(null, [counted, cutoff])!;
        await task;
        var statistics = task.GetType().GetProperty("Result")!.GetValue(task)!;
        return (statistics, counter);
    }

    private static void AssertSingleConstantGroupBy(IReadOnlyList<Expression> expressions)
    {
        var collector = new GroupByCollector();
        foreach (var expression in expressions)
            collector.Visit(expression);

        var groupBy = Assert.Single(collector.GroupBys);
        var keySelector = (LambdaExpression)StripQuotes(groupBy.Arguments[1]);
        var constant = Assert.IsType<ConstantExpression>(keySelector.Body);
        Assert.Equal(1, constant.Value);
    }

    private static Expression StripQuotes(Expression expression) =>
        expression is UnaryExpression { NodeType: ExpressionType.Quote } quote
            ? quote.Operand
            : expression;

    private static int Read(object statistics, string property) =>
        (int)statistics.GetType().GetProperty(property)!.GetValue(statistics)!;

    private static string Value(IRenderedComponent<DashboardPage> cut, string testId) =>
        cut.Find($"[data-testid='{testId}'] .sf-stat-card__value").TextContent.Trim();

    private static string CardValue(IRenderedComponent<HealthPage> cut, string testId) =>
        cut.Find($"[data-testid='{testId}'] .sf-health-card__value").TextContent.Trim();

    private static string CardBadge(IRenderedComponent<HealthPage> cut, string testId) =>
        cut.Find($"[data-testid='{testId}'] .mud-chip").TextContent.Trim();

    private static HealthWarning Warning(string code) => new()
    {
        Code = code,
        Message = $"{code} message.",
        Severity = HealthWarningSeverity.Warning
    };

    private static IReadOnlyList<(string Condition, string Body)> ReadMediaBlocks(string css)
    {
        var blocks = new List<(string Condition, string Body)>();
        var index = 0;
        while ((index = css.IndexOf("@media", index, StringComparison.Ordinal)) >= 0)
        {
            var open = css.IndexOf('{', index);
            if (open < 0)
                break;

            var depth = 0;
            var close = open;
            for (; close < css.Length; close++)
            {
                if (css[close] == '{')
                    depth++;
                else if (css[close] == '}' && --depth == 0)
                    break;
            }

            blocks.Add((css[(index + "@media".Length)..open].Trim(), css[(open + 1)..close]));
            index = close + 1;
        }

        return blocks;
    }

    private static string Description(IRenderedComponent<HealthPage> cut, string testId) =>
        cut.Find($"[data-testid='{testId}'] .sf-health-card__description")
            .TextContent.Trim();

    private static string WebFile(string relativePath) =>
        Path.Combine(FindRepositoryRoot(), "src", "SealForge.Web", relativePath);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "SealForge.Web")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the SealForge repository root.");
    }

    private sealed class ControlledHealthWarningService : IHealthWarningService
    {
        private readonly TaskCompletionSource<List<HealthWarning>> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<List<HealthWarning>> GetWarningsAsync() => _completion.Task;

        public void Complete(params HealthWarning[] warnings) =>
            _completion.TrySetResult([.. warnings]);
    }

    private sealed class FlakyHealthWarningService : IHealthWarningService
    {
        public int Calls { get; private set; }

        public Task<List<HealthWarning>> GetWarningsAsync()
        {
            Calls++;
            if (Calls == 1)
                throw new InvalidOperationException("Warning service unavailable.");

            return Task.FromResult(new List<HealthWarning>
            {
                new()
                {
                    Code = "TOKEN_STATUS_UNAVAILABLE",
                    Message = "Token status could not be read.",
                    Severity = HealthWarningSeverity.Warning
                }
            });
        }
    }

    private sealed class FailThenControlledWarningService : IHealthWarningService
    {
        private readonly TaskCompletionSource<List<HealthWarning>> _retry =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Calls { get; private set; }

        public Task<List<HealthWarning>> GetWarningsAsync()
        {
            Calls++;
            if (Calls == 1)
                throw new InvalidOperationException("Warning service unavailable.");

            return _retry.Task;
        }

        public void CompleteRetry(params HealthWarning[] warnings) =>
            _retry.TrySetResult([.. warnings]);
    }

    private sealed class SequencedHealthWarningService : IHealthWarningService
    {
        private readonly object _gate = new();
        private readonly Dictionary<int, TaskCompletionSource<List<HealthWarning>>> _controlled = [];
        private readonly Dictionary<int, List<HealthWarning>> _completed = [];
        private int _calls;
        private int _active;
        private int _maxActive;

        public int Calls
        {
            get
            {
                lock (_gate)
                    return _calls;
            }
        }

        public int MaxActiveLoads
        {
            get
            {
                lock (_gate)
                    return _maxActive;
            }
        }

        public Task<List<HealthWarning>> GetWarningsAsync()
        {
            Task<List<HealthWarning>> task;
            lock (_gate)
            {
                _calls++;
                if (_calls == 1)
                    return Task.FromResult(new List<HealthWarning>());

                var completion = new TaskCompletionSource<List<HealthWarning>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _controlled[_calls] = completion;
                if (_completed.Remove(_calls, out var completed))
                    completion.TrySetResult(completed);

                task = completion.Task;
                _active++;
                _maxActive = Math.Max(_maxActive, _active);
            }

            return TrackAsync(task);
        }

        private async Task<List<HealthWarning>> TrackAsync(Task<List<HealthWarning>> task)
        {
            try
            {
                return await task;
            }
            finally
            {
                lock (_gate)
                    _active--;
            }
        }

        public void CompleteControlled(int callNumber, params HealthWarning[] warnings)
        {
            lock (_gate)
            {
                if (_controlled.TryGetValue(callNumber, out var completion))
                    completion.TrySetResult([.. warnings]);
                else
                    _completed[callNumber] = [.. warnings];
            }
        }
    }

    private sealed class FailingHealthCheckService : HealthCheckService
    {
        public override Task<HealthReport> CheckHealthAsync(
            Func<HealthCheckRegistration, bool>? predicate,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Health checks are unavailable.");
    }

    private sealed class UnavailableStatusHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private sealed class StatusSlotsHandler : HttpMessageHandler
    {
        private readonly HardwareTokenStatusResponse _status;
        private readonly TokenSlotsResponse? _slots;

        public StatusSlotsHandler(HardwareTokenStatusResponse status, TokenSlotsResponse? slots)
        {
            _status = status;
            _slots = slots;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/token-slots")
            {
                if (_slots is null)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(_slots)
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(_status)
            });
        }
    }

    private sealed class QueryExecutionCounter
    {
        public int Executions { get; set; }

        public List<Expression> Expressions { get; } = [];
    }

    private sealed class GroupByCollector : ExpressionVisitor
    {
        public List<MethodCallExpression> GroupBys { get; } = [];

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(Queryable) &&
                node.Method.Name == nameof(Queryable.GroupBy))
            {
                GroupBys.Add(node);
            }

            return base.VisitMethodCall(node);
        }
    }

    /// <summary>
    /// Wraps an EF query so every terminal execution is counted without requiring
    /// a relational provider. Counts query executions, not physical SQL statements.
    /// </summary>
    private sealed class CountingQueryable<T> : IOrderedQueryable<T>, IAsyncEnumerable<T>
    {
        private readonly IQueryable<T> _inner;
        private readonly QueryExecutionCounter _counter;

        public CountingQueryable(IQueryable<T> inner, QueryExecutionCounter counter)
        {
            _inner = inner;
            _counter = counter;
            Provider = new CountingQueryProvider(inner.Provider, counter);
            Expression = inner.Expression;
        }

        public Type ElementType => typeof(T);
        public Expression Expression { get; }
        public IQueryProvider Provider { get; }

        public IEnumerator<T> GetEnumerator() => _inner.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public async IAsyncEnumerator<T> GetAsyncEnumerator(
            CancellationToken cancellationToken = default)
        {
            // EF's ToDictionaryAsync enumerates through IAsyncEnumerable.
            _counter.Executions++;
            await foreach (var item in ((IAsyncEnumerable<T>)_inner)
                               .WithCancellation(cancellationToken))
                yield return item;
        }
    }

    private sealed class CountingQueryProvider : IAsyncQueryProvider
    {
        private readonly IQueryProvider _inner;
        private readonly QueryExecutionCounter _counter;

        public CountingQueryProvider(IQueryProvider inner, QueryExecutionCounter counter)
        {
            _inner = inner;
            _counter = counter;
        }

        public IQueryable CreateQuery(Expression expression) =>
            _inner.CreateQuery(expression);

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) =>
            new CountingQueryable<TElement>(
                _inner.CreateQuery<TElement>(expression), _counter);

        public object? Execute(Expression expression)
        {
            _counter.Executions++;
            _counter.Expressions.Add(expression);
            return _inner.Execute(expression);
        }

        public TResult Execute<TResult>(Expression expression)
        {
            _counter.Executions++;
            _counter.Expressions.Add(expression);
            return _inner.Execute<TResult>(expression);
        }

        public TResult ExecuteAsync<TResult>(
            Expression expression,
            CancellationToken cancellationToken = default)
        {
            _counter.Executions++;
            _counter.Expressions.Add(expression);
            return ((IAsyncQueryProvider)_inner).ExecuteAsync<TResult>(
                expression, cancellationToken);
        }
    }
}
