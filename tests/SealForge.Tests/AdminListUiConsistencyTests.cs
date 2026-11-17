using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using MudBlazor;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Auth;
using SealForge.Web.HealthChecks;
using SealForge.Web.Services;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using ApiClientsPage = SealForge.Web.Components.Pages.Admin.ApiClients.Index;
using AuditPage = SealForge.Web.Components.Pages.Admin.Audit.Index;
using HealthPage = SealForge.Web.Components.Pages.Admin.Health.Index;
using JobsPage = SealForge.Web.Components.Pages.Admin.Jobs.Index;
using LdapRealmsPage = SealForge.Web.Components.Pages.Admin.LdapRealms.Index;
using LoginLimitPage = SealForge.Web.Components.Pages.Admin.LoginLimit.Index;
using UsersPage = SealForge.Web.Components.Pages.Admin.Users.Index;

namespace SealForge.Tests;

/// <summary>
/// UI contract for the admin list-page standardization: a top-right Filter button
/// toggling a collapsible filter bar (Clear + active-filter counter), row-end
/// Details entry points that open the page modal instead of editing inline, and
/// the Health page rendering its ten cards as two rows of five at desktop widths.
/// </summary>
public sealed class AdminListUiConsistencyTests
{
    [Fact]
    public async Task UsersPage_FilterBarIsCollapsedUntilToggled_AndClearResetsFilters()
    {
        await using var context = CreateUsersContext(out var options);
        SeedUsers(options);
        var cut = context.Render<UsersPage>();
        cut.WaitForAssertion(() => Assert.Contains("alice.user", cut.Markup));

        // Collapsed by default — the list keeps the full viewport until Filter is pressed.
        Assert.Empty(cut.FindAll("[data-testid='users-filter-bar']"));

        await cut.Find("[data-testid='users-filter-toggle']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='users-filter-bar']"));
        Assert.Single(cut.FindAll("[data-testid='users-filter-clear']"));

        var search = cut.FindComponents<MudTextField<string>>().Single(field => field.Instance.Label == "Search");
        await cut.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("alice"));
        cut.WaitForAssertion(() => Assert.DoesNotContain("bob.user", cut.Markup));
        cut.WaitForAssertion(() => Assert.Contains("Filter (1)", cut.Find("[data-testid='users-filter-toggle']").TextContent));

        await cut.Find("[data-testid='users-filter-clear']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("bob.user", cut.Markup));
        Assert.DoesNotContain("Filter (", cut.Find("[data-testid='users-filter-toggle']").TextContent);
    }

    [Fact]
    public async Task UsersPage_CreateFormStaysHiddenUntilTheTopRightAddButtonIsClicked()
    {
        await using var context = CreateUsersContext(out _);
        var cut = context.Render<UsersPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='users-create-open']")));

        Assert.Empty(cut.FindAll(".mud-overlay"));

        var createButton = cut.Find("[data-testid='users-create-open']");
        Assert.Equal("Create", createButton.TextContent.Trim());
        await createButton.ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("Created in the Local realm", cut.Markup));
        Assert.Contains("mud-overlay", cut.Markup);
    }

    [Fact]
    public async Task ApiClientsPage_FilterBarToggles_AndRowDetailsOpensManageDialog()
    {
        await using var context = CreateApiClientsContext(out var options);
        using (var db = new SealForgeDbContext(options))
        {
            db.ApiClients.Add(new ApiClient("CI Pipeline", "ci-pipe-01", "hash-ci", scopes: "submit;status"));
            db.ApiClients.Add(new ApiClient("Legacy Tool", "legacy-01", "hash-legacy", scopes: "status"));
            db.SaveChanges();
        }

        var cut = context.Render<ApiClientsPage>();
        cut.WaitForAssertion(() => Assert.Contains("CI Pipeline", cut.Markup));

        // Filter bar collapsed and no inline state-changing buttons at row end.
        Assert.Empty(cut.FindAll("[data-testid='api-clients-filter-bar']"));
        Assert.DoesNotContain("Rotate Key", cut.Find("tbody tr").TextContent);
        Assert.DoesNotContain("Disable", cut.Find("tbody tr").TextContent);

        await cut.Find("[data-testid='api-clients-filter-toggle']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='api-clients-filter-bar']"));
        Assert.Single(cut.FindAll("[data-testid='api-clients-filter-owner']"));
        Assert.Single(cut.FindAll("[data-testid='api-clients-filter-scopes']"));

        var search = cut.FindComponents<MudTextField<string>>().Single(field => field.Instance.Label == "Search");
        await cut.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("ci"));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Legacy Tool", cut.Markup));
        cut.WaitForAssertion(() => Assert.Contains("Filter (1)", cut.Find("[data-testid='api-clients-filter-toggle']").TextContent));

        // Row-end Details opens the manage dialog that owns the mutations.
        await cut.Find("[data-testid='api-client-details']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Client — CI Pipeline", cut.Markup));
        var dialog = cut.FindAll(".sf-dialog-card")
            .Single(element => element.TextContent.Contains("Client — CI Pipeline", StringComparison.Ordinal));

        Assert.Contains("Rotate Key", dialog.TextContent);
        Assert.Contains("Disable", dialog.TextContent);
        Assert.Contains("Key Prefix", dialog.TextContent);
        Assert.DoesNotContain("Rotate Key", cut.Find("tbody tr").TextContent);
    }

    [Fact]
    public async Task JobsPage_FilterBarNarrowsRows_AndDetailsButtonReusesTheExistingDialog()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        var job = new SigningJob("job-admin-001", "sample.exe", ArtifactType.Exe);
        job.Enqueue();
        var other = new SigningJob("job-other-002", "other.msi", ArtifactType.Msi);
        other.Enqueue();
        using (var db = new SealForgeDbContext(options))
        {
            db.SigningJobs.AddRange(job, other);
            db.SaveChanges();
        }

        var provider = context.Render<MudDialogProvider>();
        var cut = context.Render<JobsPage>();
        cut.WaitForAssertion(() => Assert.Contains("job-other-002", cut.Markup));

        Assert.Empty(cut.FindAll("[data-testid='jobs-filter-bar']"));
        await cut.Find("[data-testid='jobs-filter-toggle']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='jobs-filter-bar']"));

        var search = cut.FindComponents<MudTextField<string>>().Single(field => field.Instance.Label == "Search");
        await cut.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("job-admin-001"));
        cut.WaitForAssertion(() => Assert.DoesNotContain("job-other-002", cut.Markup));
        cut.WaitForAssertion(() => Assert.Contains("Filter (1)", cut.Find("[data-testid='jobs-filter-toggle']").TextContent));

        await cut.Find("[data-testid='job-details']").ClickAsync(new MouseEventArgs());
        provider.WaitForAssertion(() => Assert.Contains("Signing job details", provider.Markup));
        Assert.Contains("job-admin-001", provider.Markup);

        await cut.Find("[data-testid='jobs-filter-clear']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("job-other-002", cut.Markup));
        Assert.DoesNotContain("Filter (", cut.Find("[data-testid='jobs-filter-toggle']").TextContent);
    }

    [Fact]
    public async Task AuditPage_FiltersAreCollapsed_KeepExportVisible_AndOfferDetailsAction()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        using (var db = new SealForgeDbContext(options))
        {
            db.AuditEvents.Add(new AuditEvent(
                "Authentication",
                eventType: "LoginSucceeded",
                outcome: "Success",
                actorType: "AdminUser",
                data: "{\"user\":\"admin\"}"));
            db.SaveChanges();
        }

        var cut = context.Render<AuditPage>();
        cut.WaitForAssertion(() => Assert.Contains("LoginSucceeded", cut.Markup));

        // Read-only page: filters start collapsed, export stays reachable, rows expose sanitized details only.
        Assert.Empty(cut.FindAll("[data-testid='audit-filter-bar']"));
        Assert.Contains("Export Audit Log", cut.Markup);
        Assert.Single(cut.FindAll("[data-testid='audit-details']"));

        await cut.Find("[data-testid='audit-filter-toggle']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='audit-filter-bar']")));
        var bar = cut.Find("[data-testid='audit-filter-bar']");
        Assert.DoesNotContain("Apply filters", bar.TextContent);
        Assert.Contains("Clear", bar.TextContent);
        // Desktop single row: four labelled controls share one wrapping flex row.
        Assert.Equal(4, bar.QuerySelectorAll(".sf-filter-field, .sf-filter-field--sm").Length);

        var eventType = cut.FindComponents<MudSelect<string>>().Single(select => select.Instance.Label == "Event type");
        await cut.InvokeAsync(() => eventType.Instance.ValueChanged.InvokeAsync("LoginSucceeded"));
        cut.WaitForAssertion(() => Assert.Contains("Filter (1)", cut.Find("[data-testid='audit-filter-toggle']").TextContent));

        await cut.Find("[data-testid='audit-filter-clear']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.DoesNotContain("Filter (", cut.Find("[data-testid='audit-filter-toggle']").TextContent));
        Assert.Contains("LoginSucceeded", cut.Markup);
    }

    [Fact]
    public async Task LoginLimitPage_DetailsDialogOwnsUnlock_AndFilterBarIsCollapsed()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var limiter = new RecordingLoginRateLimiter();
        limiter.Entries.Add(new BlockedEntry("10.0.0.9", BlockedEntryType.Ip, DateTimeOffset.UtcNow.AddMinutes(10), 5));
        context.Services.Add(ServiceDescriptor.Singleton<IInteractiveLoginRateLimiter>(limiter));
        context.Services.Add(ServiceDescriptor.Singleton<IPasswordResetRateLimiter>(new UiPasswordResetRateLimiter()));

        var cut = context.Render<LoginLimitPage>();
        cut.WaitForAssertion(() => Assert.Contains("10.0.0.9", cut.Markup));

        Assert.Empty(cut.FindAll("[data-testid='login-limits-filter-bar']"));
        // Unlock is no longer an inline row action; the row opens the details modal.
        Assert.DoesNotContain("Unlock", cut.Markup);

        await cut.Find("[data-testid='login-limits-filter-toggle']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='login-limits-filter-bar']"));

        await cut.Find("[data-testid='login-limit-details']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Login rate limit entry", cut.Markup));
        var dialog = cut.Find("[data-testid='blocked-entry-dialog']");
        Assert.Contains("10.0.0.9", dialog.InnerHtml);
        Assert.Contains("Unlock", dialog.TextContent);

        await dialog.QuerySelector("button[data-testid='blocked-entry-unlock']")!
            .ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Unlocked Ip: 10.0.0.9", cut.Markup));
        Assert.Empty(cut.FindAll("[data-testid='blocked-entry-dialog']"));
        Assert.Equal(("10.0.0.9", BlockedEntryType.Ip), limiter.LastUnlock);
    }

    [Fact]
    public async Task LdapRealmsPage_FilterBarToggles_AndDetailsDialogIsReadOnly()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        using (var db = new SealForgeDbContext(options))
        {
            db.AuthRealms.Add(new AuthRealm(AuthRealm.LocalRealmName, "Local authentication", isBuiltIn: true));
            db.SaveChanges();
        }
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(
            new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(new UnusedSessionAuthorizationGuard()));
        context.Services.AddScoped<AdminAuthRealmService>();

        var cut = context.Render<LdapRealmsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Local authentication", cut.Markup));

        Assert.Empty(cut.FindAll("[data-testid='ldap-realms-filter-bar']"));
        await cut.Find("[data-testid='ldap-realms-filter-toggle']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='ldap-realms-filter-bar']"));

        var search = cut.FindComponents<MudTextField<string>>().Single(field => field.Instance.Label == "Search");
        await cut.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("does-not-exist"));
        cut.WaitForAssertion(() =>
            Assert.Contains("No authentication realms match the selected filters.", cut.Markup));

        await cut.Find("[data-testid='ldap-realms-filter-clear']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("local", cut.Markup));

        await cut.Find("[data-testid='ldap-realm-details']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Realm — Local authentication", cut.Markup));
        var dialog = cut.Find("[data-testid='ldap-realm-dialog']");
        Assert.Contains("Shown on login screen", dialog.TextContent);
        Assert.Contains("Not configured", dialog.InnerHtml);
        // Read-only surface: the dialog must not invent mutations.
        Assert.DoesNotContain("Unlock", dialog.TextContent);
        Assert.DoesNotContain("Save", dialog.TextContent);
        Assert.DoesNotContain("Delete", dialog.TextContent);
    }

    [Fact]
    public async Task HealthPage_RendersTenCardsInTwoFiveCardGrids()
    {
        var snapshotService = await CreateSnapshotServiceAsync();
        await using var context = CreateHealthPageContext(snapshotService);
        var cut = context.Render<HealthPage>();
        cut.WaitForAssertion(() => Assert.Contains("health-card-trust-bundle", cut.Markup));

        var grids = cut.FindAll(".sf-health-grid");
        Assert.Equal(2, grids.Count);
        foreach (var grid in grids)
        {
            Assert.Equal(5, grid.QuerySelectorAll(":scope > .mud-grid-item").Length);
        }

        var cardIds = cut.FindAll("[data-testid^='health-card-']")
            .Select(card => card.GetAttribute("data-testid"))
            .ToList();
        Assert.Equal(10, cardIds.Count);
        Assert.Equal(10, cut.FindAll(".sf-health-card__body").Count);
        Assert.DoesNotContain(null, cardIds);
    }

    [Fact]
    public void AppCss_FixesFiveColumnsAtDesktopAndSizesFilterFields()
    {
        var css = ReadWebFile(Path.Combine("wwwroot", "app.css"));

        Assert.Contains(".sf-health-grid > .mud-grid-item", css);
        Assert.Contains("@media (min-width: 1280px)", css);
        Assert.Contains("flex: 0 0 20%;", css);
        Assert.Contains("flex: 0 0 25%;", css);
        Assert.Contains(".sf-filter-field--sm", css);
        Assert.Contains(".sf-filter-bar__clear", css);
    }

    // ── helpers ─────────────────────────────────────────────

    private static void SeedUsers(Microsoft.EntityFrameworkCore.DbContextOptions<SealForgeDbContext> options)
    {
        using var db = new SealForgeDbContext(options);
        var realm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
        var alice = new User("Alice Example", isAdmin: true);
        var bob = new User("Bob Example");
        alice.AddIdentity(new UserIdentity("alice.user", realm, "password-hash"));
        bob.AddIdentity(new UserIdentity("bob.user", realm, "password-hash"));
        bob.Disable();
        db.AuthRealms.Add(realm);
        db.Users.AddRange(alice, bob);
        db.SaveChanges();
    }

    private static BunitContext CreateUsersContext(
        out Microsoft.EntityFrameworkCore.DbContextOptions<SealForgeDbContext> options)
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        options = UiRenderTestHelpers.AddDatabase(context);
        UiRenderTestHelpers.AddHttpContext(context, new ClaimsPrincipal(new ClaimsIdentity("Test")));
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<IUserManagementService>(new UiUserManagementService()));
        context.Services.Add(ServiceDescriptor.Describe(
            typeof(AdminPasswordResetService),
            typeof(AdminPasswordResetService),
            ServiceLifetime.Scoped));
        context.Services.Add(ServiceDescriptor.Singleton<IPasswordResetRateLimiter>(new UiPasswordResetRateLimiter()));
        return context;
    }

    private static BunitContext CreateApiClientsContext(
        out Microsoft.EntityFrameworkCore.DbContextOptions<SealForgeDbContext> options)
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        options = UiRenderTestHelpers.AddDatabase(context);
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(new UiAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<IApiKeyCredentialService>(new UnusedApiKeyCredentialService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(new UnusedSessionAuthorizationGuard()));
        context.Services.Add(ServiceDescriptor.Scoped<AdminApiClientService, AdminApiClientService>());
        return context;
    }

    private static BunitContext CreateHealthPageContext(HealthSnapshotService snapshotService)
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        context.Services.AddLogging();
        context.Services.AddSingleton(snapshotService);
        context.Services.AddSingleton<IHealthWarningService>(new UiHealthWarningService());
        context.Services.AddSingleton<ITlsCertificateMetadataService>(new UiTlsCertificateMetadataService());
        return context;
    }

    private static async Task<HealthSnapshotService> CreateSnapshotServiceAsync()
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
            .ConfigurePrimaryHttpMessageHandler(() => new StaticTokenStatusHandler());
        services.AddHealthChecks()
            .AddCheck<WorkerTokenHealthCheck>("token-health", failureStatus: HealthStatus.Degraded);

        var provider = services.BuildServiceProvider();
        var snapshotService = new HealthSnapshotService(
            provider.GetRequiredService<HealthCheckService>(),
            provider.GetRequiredService<ILogger<HealthSnapshotService>>());
        await snapshotService.RefreshNowAsync(CancellationToken.None);
        return snapshotService;
    }

    private static string ReadWebFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "SealForge.Web", relativePath);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not locate src/SealForge.Web/{relativePath}");
    }

    private sealed class RecordingLoginRateLimiter : IInteractiveLoginRateLimiter
    {
        public List<BlockedEntry> Entries { get; } = [];

        public (string Key, BlockedEntryType Type)? LastUnlock { get; private set; }

        public int IncrementIpFailure(string ip) => 1;

        public int IncrementUsernameFailure(string username) => 1;

        public TimeSpan GetRemainingIpBlockTime(string ip) => TimeSpan.Zero;

        public TimeSpan GetRemainingUsernameBlockTime(string username) => TimeSpan.Zero;

        public void Reset(string ip, string username)
        {
        }

        public void Unlock(string key, BlockedEntryType type) => LastUnlock = (key, type);

        public IReadOnlyList<BlockedEntry> GetAllBlockedEntries() => Entries;
    }

    private sealed class UnusedApiKeyCredentialService : IApiKeyCredentialService
    {
        public ApiKeyCredentialResult CreateKey(string name, string? scopes = null)
            => throw new NotSupportedException();

        public ApiKeyCredentialResult RotateKey(ApiClient client)
            => throw new NotSupportedException();
    }

    private sealed class UnusedSessionAuthorizationGuard : ISessionAuthorizationGuard
    {
        public Task<SessionGuardResult> AuthorizeAsync(
            string category,
            bool requireAdmin = true,
            bool requireMfaFresh = true,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<SessionGuardResult> AuthorizeAsync(
            ClaimsPrincipal principal,
            string category,
            bool requireAdmin = true,
            bool requireMfaFresh = true,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class StaticTokenStatusHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var payload = request.RequestUri?.AbsolutePath == "/api/v1/token-slots"
                ? (object)new TokenSlotsResponse(
                    Tokens: [],
                    LoadedLibraries: [],
                    CheckedAtUtc: DateTimeOffset.UtcNow,
                    PcscDiagnostic: PcscDiagnosticStatus.Reachable)
                : UiTestData.DetectedToken();

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(payload)
            });
        }
    }
}
