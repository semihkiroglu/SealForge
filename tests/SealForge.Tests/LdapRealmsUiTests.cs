using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Extensions;
using Npgsql;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Web.Components.Layout;
using SealForge.Web.Services;
using LdapRealmsPage = SealForge.Web.Components.Pages.Admin.LdapRealms.Index;

namespace SealForge.Tests;

/// <summary>
/// Contract for the Realms admin surface: the route/menu rename, the local/LDAP
/// type column, the filter bar, and the complete Add LDAP Realm flow with fresh
/// MFA, validation, audit and encrypted bind-secret persistence.
/// </summary>
public sealed class LdapRealmsUiTests
{
    [Fact]
    public void Page_UsesRealmsRouteAndDropsLegacyRoute()
    {
        var routes = typeof(LdapRealmsPage)
            .GetCustomAttributes<RouteAttribute>(inherit: false)
            .Select(attribute => attribute.Template)
            .ToArray();

        Assert.Contains("/admin/realms", routes);
        Assert.DoesNotContain("/admin/ldap-realms", routes);
    }

    [Fact]
    public async Task NavMenu_ShowsRealmsLinkUnderAdminPolicy()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);

        var cut = context.Render<NavMenu>();

        var link = cut.Find("a[href='/admin/realms']");
        Assert.Equal("Realms", link.TextContent.Trim());
        Assert.Empty(cut.FindAll("a[href='/admin/ldap-realms']"));
    }

    [Fact]
    public async Task Page_ShowsTypeChipsAndFiltersByTypeEnabledAndLoginVisibility()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);
        context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(
            new GatedAdminAuthorizationService()));
        context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(new UiAuditService()));
        context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(new GatedSessionGuard()));
        context.Services.AddScoped<AdminAuthRealmService>();
        using (var db = new SealForgeDbContext(options))
        {
            var local = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);
            var visible = new AuthRealm("ldap-visible", "Visible LDAP", isBuiltIn: false);
            var hidden = new AuthRealm("ldap-hidden", "Hidden LDAP", isBuiltIn: false);
            hidden.SetLoginEnabled(false);
            var disabled = new AuthRealm("ldap-disabled", "Disabled LDAP", isBuiltIn: false);
            disabled.SetEnabled(false);
            db.AuthRealms.AddRange(local, visible, hidden, disabled);
            db.SaveChanges();
        }

        var cut = context.Render<LdapRealmsPage>();
        cut.WaitForAssertion(() => Assert.Contains("Visible LDAP", cut.Markup));
        Assert.Contains("Admin — Realms", cut.Markup);

        var typeChips = cut.FindAll("[data-testid='ldap-realm-type']")
            .Select(chip => chip.TextContent.Trim())
            .ToList();
        Assert.Contains("Local", typeChips);
        Assert.Equal(3, typeChips.Count(chip => chip == "LDAP"));

        await cut.Find("[data-testid='ldap-realms-filter-toggle']").ClickAsync(new MouseEventArgs());
        Assert.Single(cut.FindAll("[data-testid='ldap-realms-filter-bar']"));

        await SelectFilterAsync(cut, "Type", "ldap");
        cut.WaitForAssertion(() => Assert.DoesNotContain(RowTexts(cut), text => text.Contains("local", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(RowTexts(cut), text => text.Contains("Visible LDAP", StringComparison.Ordinal));
        Assert.Contains(RowTexts(cut), text => text.Contains("Hidden LDAP", StringComparison.Ordinal));
        Assert.Contains(RowTexts(cut), text => text.Contains("Disabled LDAP", StringComparison.Ordinal));

        await SelectFilterAsync(cut, "Enabled", "disabled");
        cut.WaitForAssertion(() => Assert.DoesNotContain(RowTexts(cut), text => text.Contains("Visible LDAP", StringComparison.Ordinal)));
        Assert.Contains(RowTexts(cut), text => text.Contains("Disabled LDAP", StringComparison.Ordinal));
        Assert.DoesNotContain(RowTexts(cut), text => text.Contains("Hidden LDAP", StringComparison.Ordinal));

        await SelectFilterAsync(cut, "Enabled", "all");
        await SelectFilterAsync(cut, "Login", "hidden");
        cut.WaitForAssertion(() => Assert.DoesNotContain(RowTexts(cut), text => text.Contains("Visible LDAP", StringComparison.Ordinal)));
        Assert.Contains(RowTexts(cut), text => text.Contains("Hidden LDAP", StringComparison.Ordinal));
        Assert.DoesNotContain(RowTexts(cut), text => text.Contains("Disabled LDAP", StringComparison.Ordinal));

        await cut.Find("[data-testid='ldap-realms-filter-clear']").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains(RowTexts(cut), text => text.Contains("Visible LDAP", StringComparison.Ordinal)));
        Assert.Contains(RowTexts(cut), text => text.Contains("Disabled LDAP", StringComparison.Ordinal));
        Assert.Contains("Filter", cut.Find("[data-testid='ldap-realms-filter-toggle']").TextContent);
        Assert.DoesNotContain("Filter (", cut.Find("[data-testid='ldap-realms-filter-toggle']").TextContent);
    }

    [Fact]
    public async Task CreateDialog_ShowsValidationErrorsForEmptyRequiredFields()
    {
        await using var page = await PageFixture.CreateAsync();

        await page.OpenCreateDialogAsync();
        Assert.Equal("389", page.Field("Port").GetState(x => x.Value));
        await page.SetFieldAsync("Port", string.Empty);
        await page.ClickCreateAsync();

        page.Cut.WaitForAssertion(() =>
        {
            Assert.Contains("Realm name is required.", page.Cut.Markup);
            Assert.Contains("LDAP server is required.", page.Cut.Markup);
            Assert.Contains("Port must be between 1 and 65535.", page.Cut.Markup);
        });
        Assert.Equal(0, await page.CountLdapRealmsAsync());
        Assert.False(page.CreateButton.HasAttribute("disabled"));
        Assert.Single(page.Cut.FindAll("[data-testid='ldap-realm-create-dialog']"));
    }

    [Fact]
    public async Task CreateDialog_RejectsReservedLocalNameAndDuplicateName()
    {
        await using var page = await PageFixture.CreateAsync(seedDuplicate: true);
        await page.OpenCreateDialogAsync();

        await page.FillValidFormAsync(name: " Local ");
        await page.ClickCreateAsync();
        page.Cut.WaitForAssertion(() =>
            Assert.Contains("The 'local' realm name is reserved.", page.Cut.Markup));
        Assert.Equal(1, await page.CountLdapRealmsAsync());

        await page.SetFieldAsync("Name", "CORP-EU");
        await page.ClickCreateAsync();
        page.Cut.WaitForAssertion(() =>
            Assert.Contains("A realm with this name already exists.", page.Cut.Markup));
        Assert.Equal(1, await page.CountLdapRealmsAsync());
        Assert.False(page.CreateButton.HasAttribute("disabled"));
    }

    [Fact]
    public async Task CreateDialog_GuardDeniedShowsReasonAndWritesNothing()
    {
        await using var page = await PageFixture.CreateAsync();
        page.Guard.Result = new SessionGuardResult(false, "Session was revoked — sign in again.");
        await page.OpenCreateDialogAsync();
        await page.FillValidFormAsync(name: "blocked-realm");

        await page.ClickCreateAsync();

        page.Cut.WaitForAssertion(() => Assert.Contains("Session was revoked", page.Cut.Markup));
        Assert.Equal(0, await page.CountLdapRealmsAsync());
        Assert.Empty(page.Audit.AuditRecords);
        Assert.Single(page.Cut.FindAll("[data-testid='ldap-realm-create-dialog']"));
        Assert.Equal(1, page.Guard.CallCount);
    }

    [Fact]
    public async Task CreateDialog_PersistsLdapRealmRefreshesListEncryptsSecretAndAudits()
    {
        await using var page = await PageFixture.CreateAsync();
        await page.OpenCreateDialogAsync();
        await page.FillValidFormAsync(
            name: " corp-eu ",
            displayName: "Corporate EU",
            server: "ldap.corp.example",
            port: "636",
            baseDn: "DC=corp,DC=example",
            bindDn: "CN=svc-sealforge,DC=corp,DC=example",
            bindSecret: "s3cr3t!",
            filter: "(sAMAccountName={0})");

        await page.ClickCreateAsync();

        page.Cut.WaitForAssertion(() =>
        {
            Assert.Empty(page.Cut.FindAll("[data-testid='ldap-realm-create-dialog']"));
            Assert.Contains("LDAP realm created successfully.", page.Cut.Markup);
            Assert.Contains("Corporate EU", page.Cut.Markup);
        });

        await using var db = new SealForgeDbContext(page.DbOptions);
        var realm = await db.AuthRealms.AsNoTracking().SingleAsync(candidate => candidate.Name == "corp-eu");
        Assert.Equal("Corporate EU", realm.DisplayName);
        Assert.True(realm.IsLdap);
        Assert.True(realm.Enabled);
        Assert.True(realm.LoginEnabled);
        Assert.Equal("ldap.corp.example", realm.LdapServer);
        Assert.Equal(636, realm.LdapPort);
        Assert.Equal("DC=corp,DC=example", realm.LdapBaseDn);
        Assert.Equal("CN=svc-sealforge,DC=corp,DC=example", realm.LdapBindDn);
        Assert.Equal("(sAMAccountName={0})", realm.LdapFilter);
        Assert.Equal("s3cr3t!", realm.LdapBindSecret);

        // The value the protector handed to the provider was the plaintext, and
        // the value read back from the store was ciphertext.
        Assert.Contains("s3cr3t!", page.Protector.ProtectedValues);
        Assert.Contains(
            page.Protector.UnprotectedValues,
            value => value.StartsWith("sf-enc:", StringComparison.Ordinal));

        var audit = Assert.Single(page.Audit.AuditRecords, record => record.EventType == "AuthRealmCreated");
        Assert.Equal("AuthRealmManagement", audit.Category);
        Assert.Equal(AuditOutcomes.Success, audit.Outcome);
        Assert.Equal(AuditActorTypes.AdminUser, audit.ActorType);
        Assert.Equal(page.AdminId, audit.ActorUserId);
        Assert.Equal(realm.Id, audit.Metadata!["RealmId"]);
        Assert.DoesNotContain(
            "s3cr3t!",
            string.Join("|", audit.Metadata.Values.Select(value => value?.ToString())),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateDialog_StaleMfaShowsModalAndCancelReleasesForRetry()
    {
        await using var page = await PageFixture.CreateAsync(freshMfa: false);
        await page.OpenCreateDialogAsync();
        await page.FillValidFormAsync(name: "retry-realm");

        await page.ClickCreateAsync();
        page.Cut.WaitForAssertion(() =>
            Assert.Single(page.Cut.FindAll("[data-testid='mfa-reverification-modal']")));
        Assert.Equal(0, await page.CountLdapRealmsAsync());
        Assert.True(page.CreateButton.HasAttribute("disabled"));

        await page.CancelMfaAsync();

        page.Cut.WaitForAssertion(() =>
        {
            Assert.Empty(page.Cut.FindAll("[data-testid='mfa-reverification-modal']"));
            Assert.False(page.CreateButton.HasAttribute("disabled"));
            Assert.Single(page.Cut.FindAll("[data-testid='ldap-realm-create-dialog']"));
        });
        Assert.Equal(0, await page.CountLdapRealmsAsync());
        Assert.Equal("retry-realm", page.Field("Name").GetState(x => x.Value));

        page.AdminAuth.Current = PageFixture.FreshAuthorization(page.AdminId);
        await page.ClickCreateAsync();

        page.Cut.WaitForAssertion(() =>
        {
            Assert.Empty(page.Cut.FindAll("[data-testid='ldap-realm-create-dialog']"));
            Assert.Contains("retry-realm", page.Cut.Markup);
        });
        Assert.Equal(1, await page.CountLdapRealmsAsync());
    }

    [Fact]
    public async Task CreateDialog_VerifiedMfaResumesExactlyOnce()
    {
        await using var page = await PageFixture.CreateAsync(freshMfa: false);
        await page.OpenCreateDialogAsync();
        await page.FillValidFormAsync(name: "mfa-realm");

        await page.ClickCreateAsync();
        page.Cut.WaitForAssertion(() =>
            Assert.Single(page.Cut.FindAll("[data-testid='mfa-reverification-modal']")));
        var staleVerified = page.Cut
            .FindComponent<SealForge.Web.Components.Pages.Admin.MfaReVerificationModal>()
            .Instance.OnVerified;

        page.AdminAuth.Current = PageFixture.FreshAuthorization(page.AdminId);
        page.Context.JSInterop
            .Setup<MfaReVerificationClientResult>("SealForge.mfaReverify", _ => true)
            .SetResult(new MfaReVerificationClientResult(true, false, 0, 3, "ok"));

        page.Cut.Find("[data-testid='mfa-reverification-modal'] input").Input("123456");
        var modal = page.Cut.Find("[data-testid='mfa-reverification-modal']");
        await modal.QuerySelectorAll("button")
            .Single(button => button.TextContent.Trim() == "Verify")
            .ClickAsync(new MouseEventArgs());

        page.Cut.WaitForAssertion(() =>
            Assert.Empty(page.Cut.FindAll("[data-testid='ldap-realm-create-dialog']")));
        Assert.Equal(1, await page.CountLdapRealmsAsync());
        Assert.Equal(1, page.Guard.CallCount);
        Assert.Single(page.Audit.AuditRecords);

        // A stale verification callback must not create a second realm even when
        // a fresh, valid form is queued in the dialog.
        await page.OpenCreateDialogAsync();
        await page.FillValidFormAsync(name: "replay-realm");
        await page.Cut.InvokeAsync(() => staleVerified.InvokeAsync());
        Assert.Equal(1, await page.CountLdapRealmsAsync());
        Assert.Equal(1, page.Guard.CallCount);
        Assert.Single(page.Audit.AuditRecords);
        await using (var db = new SealForgeDbContext(page.DbOptions))
            Assert.False(await db.AuthRealms.AnyAsync(realm => realm.Name == "replay-realm"));
    }

    [Fact]
    public void LocalRealm_CannotBeDisabledOrHidden()
    {
        var realm = new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true);

        Assert.Throws<InvalidOperationException>(() => realm.SetEnabled(false));
        Assert.Throws<InvalidOperationException>(() => realm.SetLoginEnabled(false));
        Assert.True(realm.Enabled);
        Assert.True(realm.LoginEnabled);
    }

    private static List<string> RowTexts(IRenderedComponent<LdapRealmsPage> cut) =>
        cut.FindAll("tbody tr").Select(row => row.TextContent).ToList();

    private static async Task SelectFilterAsync(
        IRenderedComponent<LdapRealmsPage> cut,
        string label,
        string value)
    {
        var select = cut.FindComponents<MudSelect<string>>()
            .Single(component => component.Instance.Label == label);
        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(value));
    }

    private sealed class PageFixture : IAsyncDisposable
    {
        private PageFixture()
        {
        }

        public BunitContext Context { get; private init; } = null!;
        public DbContextOptions<SealForgeDbContext> DbOptions { get; private init; } = null!;
        public GatedAdminAuthorizationService AdminAuth { get; private init; } = new();
        public GatedSessionGuard Guard { get; private init; } = new();
        public UiAuditService Audit { get; private init; } = new();
        public EnvelopeSecretProtector Protector { get; private init; } = null!;
        public Guid AdminId { get; private init; }
        public IRenderedComponent<LdapRealmsPage> Cut { get; private set; } = null!;
        public IElement CreateButton => Cut.Find("[data-testid='ldap-realm-create-submit']");

        public static async Task<PageFixture> CreateAsync(
            bool freshMfa = true,
            bool seedDuplicate = false)
        {
            var protector = new EnvelopeSecretProtector();
            var services = new ServiceCollection();
            services.AddSingleton<ISecretProtector>(protector);
            // A dedicated EF internal provider gives this fixture its own model
            // cache, so a model built by another test without a protector cannot
            // mask the converter under test.
            var efServices = new ServiceCollection();
            efServices.AddEntityFrameworkInMemoryDatabase();
            var efProvider = efServices.BuildServiceProvider();
            services.AddDbContext<SealForgeDbContext>((serviceProvider, options) =>
                options.UseInternalServiceProvider(efProvider)
                    .UseApplicationServiceProvider(serviceProvider)
                    .UseInMemoryDatabase($"ldap-realms-ui-{Guid.NewGuid():N}"));
            var provider = services.BuildServiceProvider();
            var dbOptions = provider.GetRequiredService<DbContextOptions<SealForgeDbContext>>();
            using (var diContext = provider.GetRequiredService<SealForgeDbContext>())
            {
                Assert.NotNull(diContext.Model
                    .FindEntityType(typeof(AuthRealm))!
                    .FindProperty(nameof(AuthRealm.LdapBindSecret))!
                    .GetValueConverter());
            }

            var context = UiRenderTestHelpers.CreateContext();
            UiRenderTestHelpers.SetUser(context, isAdmin: true);
            context.Services.Add(ServiceDescriptor.Scoped<SealForgeDbContext>(
                _ => new SealForgeDbContext(dbOptions)));

            var fixture = new PageFixture
            {
                Context = context,
                DbOptions = dbOptions,
                Protector = protector,
                Audit = new UiAuditService(),
                AdminAuth = new GatedAdminAuthorizationService(),
                Guard = new GatedSessionGuard(),
                AdminId = Guid.NewGuid()
            };
            var adminAuth = fixture.AdminAuth;
            adminAuth.Current = freshMfa
                ? FreshAuthorization(fixture.AdminId)
                : StaleAuthorization(fixture.AdminId);
            fixture.Context.Services.Add(ServiceDescriptor.Singleton<IAdminActionAuthorizationService>(adminAuth));
            fixture.Context.Services.Add(ServiceDescriptor.Singleton<ISessionAuthorizationGuard>(fixture.Guard));
            fixture.Context.Services.Add(ServiceDescriptor.Singleton<IAuditService>(fixture.Audit));
            fixture.Context.Services.Add(ServiceDescriptor.Singleton(protector));
            fixture.Context.Services.AddScoped<AdminAuthRealmService>();

            await using (var db = new SealForgeDbContext(dbOptions))
            {
                db.AuthRealms.Add(new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true));
                if (seedDuplicate)
                    db.AuthRealms.Add(new AuthRealm("corp-eu", "Existing Corporate EU", isBuiltIn: false));
                await db.SaveChangesAsync();
            }

            fixture.Cut = fixture.Context.Render<LdapRealmsPage>();
            fixture.Cut.WaitForAssertion(() => Assert.Contains("Local", fixture.Cut.Markup));
            return fixture;
        }

        public static AdminActionAuthorization FreshAuthorization(Guid adminId) => new()
        {
            IsAdmin = true,
            IsMfaAuthenticated = true,
            IsMfaFresh = true,
            AdminUserId = adminId.ToString()
        };

        public static AdminActionAuthorization StaleAuthorization(Guid adminId) => new()
        {
            IsAdmin = true,
            IsMfaAuthenticated = true,
            IsMfaFresh = false,
            AdminUserId = adminId.ToString()
        };

        public async Task OpenCreateDialogAsync()
        {
            await Cut.Find("[data-testid='ldap-realm-add']").ClickAsync(new MouseEventArgs());
            Cut.WaitForAssertion(() =>
                Assert.Single(Cut.FindAll("[data-testid='ldap-realm-create-dialog']")));
        }

        public async Task FillValidFormAsync(
            string name = "corp-eu",
            string displayName = "Corporate EU",
            string server = "ldap.corp.example",
            string port = "389",
            string baseDn = "DC=corp,DC=example",
            string? bindDn = null,
            string? bindSecret = null,
            string filter = "(uid={0})")
        {
            await SetFieldAsync("Name", name);
            await SetFieldAsync("Display Name", displayName);
            await SetFieldAsync("LDAP Server", server);
            await SetFieldAsync("Port", port);
            await SetFieldAsync("Base DN", baseDn);
            await SetFieldAsync("Bind DN or account name", bindDn ?? string.Empty);
            await SetFieldAsync("Bind Secret", bindSecret ?? string.Empty);
            await SetFieldAsync("Search Filter", filter);
        }

        public async Task SetFieldAsync(string label, string value)
        {
            var field = Cut.FindComponents<MudTextField<string>>()
                .Single(component => component.Instance.Label == label);
            await Cut.InvokeAsync(() => field.Instance.ValueChanged.InvokeAsync(value));
        }

        public MudTextField<string> Field(string label) =>
            Cut.FindComponents<MudTextField<string>>()
                .Single(component => component.Instance.Label == label)
                .Instance;

        public Task ClickCreateAsync() =>
            Cut.Find("[data-testid='ldap-realm-create-submit']").ClickAsync(new MouseEventArgs());

        public async Task CancelMfaAsync()
        {
            var modal = Cut.Find("[data-testid='mfa-reverification-modal']");
            await modal.QuerySelectorAll("button")
                .Single(button => button.TextContent.Trim() == "Cancel")
                .ClickAsync(new MouseEventArgs());
        }

        public async Task<int> CountLdapRealmsAsync()
        {
            await using var db = new SealForgeDbContext(DbOptions);
            return await db.AuthRealms.CountAsync(realm => !realm.IsBuiltIn);
        }

        public async ValueTask DisposeAsync()
        {
            AdminAuth.ReleaseAll();
            await Context.DisposeAsync();
        }
    }

    private sealed class GatedAdminAuthorizationService : IAdminActionAuthorizationService
    {
        private int _callCount;

        public AdminActionAuthorization Current { get; set; } =
            PageFixture.FreshAuthorization(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));

        public int CallCount => Volatile.Read(ref _callCount);

        public Task<AdminActionAuthorization> GetCurrentAsync()
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult(Current);
        }

        public void ReleaseAll()
        {
        }
    }

    private sealed class GatedSessionGuard : ISessionAuthorizationGuard
    {
        private int _callCount;

        public SessionGuardResult Result { get; set; } = new(true, null);
        public int CallCount => Volatile.Read(ref _callCount);

        public Task<SessionGuardResult> AuthorizeAsync(
            string category,
            bool requireAdmin = true,
            bool requireMfaFresh = true,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult(Result);
        }

        public Task<SessionGuardResult> AuthorizeAsync(
            ClaimsPrincipal principal,
            string category,
            bool requireAdmin = true,
            bool requireMfaFresh = true,
            CancellationToken cancellationToken = default)
            => AuthorizeAsync(category, requireAdmin, requireMfaFresh, cancellationToken);
    }

    /// <summary>
    /// Encrypts to a recognizable envelope and refuses to decrypt anything that
    /// was not protected, so a plaintext-at-rest regression fails the read.
    /// </summary>
    private sealed class EnvelopeSecretProtector : ISecretProtector
    {
        private const string Prefix = "sf-enc:";

        public List<string> ProtectedValues { get; } = [];
        public List<string> UnprotectedValues { get; } = [];

        public string Protect(string plaintext)
        {
            ProtectedValues.Add(plaintext);
            return Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        }

        public string Unprotect(string protectedValue)
        {
            UnprotectedValues.Add(protectedValue);
            if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Plaintext value found at rest.");

            return Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue[Prefix.Length..]));
        }
    }
}

/// <summary>
/// Service-level checks for the LDAP realm create contract: authorization,
/// field validation, reserved/duplicate names and audit-free failure paths.
/// </summary>
public sealed class AdminAuthRealmServiceTests
{
    [Fact]
    public async Task CreateAsync_RequiresFreshMfaAdmin()
    {
        await using var fixture = await ServiceFixture.CreateAsync(
            new AdminActionAuthorization
            {
                IsAdmin = true,
                IsMfaAuthenticated = true,
                IsMfaFresh = false,
                AdminUserId = Guid.NewGuid().ToString()
            });

        var result = await fixture.Service.CreateLdapRealmAsync(ServiceFixture.ValidRequest());

        Assert.False(result.Succeeded);
        Assert.Contains("fresh MFA", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await fixture.CountLdapRealmsAsync());
        Assert.Empty(fixture.Audit.AuditRecords);
    }

    [Fact]
    public async Task CreateAsync_CollectsRequiredFieldErrors()
    {
        await using var fixture = await ServiceFixture.CreateAsync();

        var result = await fixture.Service.CreateLdapRealmAsync(new CreateLdapRealmRequest(
            Name: " ",
            DisplayName: "",
            LdapServer: "",
            Port: "",
            BaseDn: "",
            BindDn: null,
            BindSecret: null,
            SearchFilter: null));

        Assert.False(result.Succeeded);
        Assert.Equal("Realm name is required.", result.FieldErrors["Name"]);
        Assert.Equal("Display name is required.", result.FieldErrors["DisplayName"]);
        Assert.Equal("LDAP server is required.", result.FieldErrors["LdapServer"]);
        Assert.Equal("Port must be between 1 and 65535.", result.FieldErrors["Port"]);
        Assert.Equal("Base DN is required.", result.FieldErrors["BaseDn"]);
        Assert.Equal(0, await fixture.CountLdapRealmsAsync());
    }

    [Fact]
    public async Task CreateAsync_RejectsReservedLocalNameAndDuplicateName()
    {
        await using var fixture = await ServiceFixture.CreateAsync();
        await fixture.SeedLdapRealmAsync("corp-eu");

        var reserved = await fixture.Service.CreateLdapRealmAsync(
            ServiceFixture.ValidRequest() with { Name = " LOCAL " });
        Assert.False(reserved.Succeeded);
        Assert.Equal("The 'local' realm name is reserved.", reserved.FieldErrors["Name"]);

        var duplicate = await fixture.Service.CreateLdapRealmAsync(
            ServiceFixture.ValidRequest() with { Name = "CORP-EU " });
        Assert.False(duplicate.Succeeded);
        Assert.Equal("A realm with this name already exists.", duplicate.FieldErrors["Name"]);
        Assert.Equal(1, await fixture.CountLdapRealmsAsync());
    }

    [Fact]
    public async Task CreateAsync_GuardDeniedReturnsGuardReasonAndWritesNothing()
    {
        var adminId = Guid.NewGuid();
        await using var fixture = await ServiceFixture.CreateAsync(
            new AdminActionAuthorization
            {
                IsAdmin = true,
                IsMfaAuthenticated = true,
                IsMfaFresh = true,
                AdminUserId = adminId.ToString()
            },
            new SessionGuardResult(false, "Session was revoked — sign in again."));

        var result = await fixture.Service.CreateLdapRealmAsync(ServiceFixture.ValidRequest());

        Assert.False(result.Succeeded);
        Assert.Equal("Session was revoked — sign in again.", result.Error);
        Assert.Empty(result.FieldErrors);
        Assert.Equal(1, fixture.Guard.CallCount);
        Assert.Equal("AuthRealmManagement", fixture.Guard.LastCategory);
        Assert.True(fixture.Guard.LastRequireAdmin);
        Assert.True(fixture.Guard.LastRequireMfaFresh);
        Assert.Equal(0, fixture.AdminAuth.CallCount);
        Assert.Equal(0, await fixture.CountLdapRealmsAsync());
        Assert.Empty(fixture.Audit.AuditRecords);
    }

    [Fact]
    public async Task CreateAsync_RejectsBindSecretOverUtf8ByteLimit()
    {
        await using var fixture = await ServiceFixture.CreateAsync();
        var secret = new string('ş', 601);
        Assert.Equal(1202, Encoding.UTF8.GetByteCount(secret));

        var result = await fixture.Service.CreateLdapRealmAsync(ServiceFixture.ValidRequest() with
        {
            BindDn = "CN=svc-sealforge,DC=corp,DC=example",
            BindSecret = secret
        });

        Assert.False(result.Succeeded);
        Assert.Contains("bytes", result.FieldErrors["BindSecret"], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await fixture.CountLdapRealmsAsync());
        Assert.Empty(fixture.Audit.AuditRecords);
    }

    [Fact]
    public async Task CreateAsync_MapsUniqueViolationToDuplicateName()
    {
        await using var fixture = await ServiceFixture.CreateAsync(dbFactory: options =>
            new FailingSaveDbContext(options, new DbUpdateException(
                "duplicate key",
                new PostgresException(
                    "duplicate key value violates unique constraint",
                    "ERROR",
                    "ERROR",
                    "23505",
                    constraintName: "IX_auth_realms_Name"))));

        var result = await fixture.Service.CreateLdapRealmAsync(ServiceFixture.ValidRequest());

        Assert.False(result.Succeeded);
        Assert.Equal("A realm with this name already exists.", result.FieldErrors["Name"]);
        Assert.Empty(fixture.Audit.AuditRecords);
    }

    [Fact]
    public async Task CreateAsync_MapsOtherUpdateFailureToGenericSaveError()
    {
        await using var fixture = await ServiceFixture.CreateAsync(dbFactory: options =>
            new FailingSaveDbContext(options, new DbUpdateException(
                "write failed",
                new InvalidOperationException("disk full"))));

        var result = await fixture.Service.CreateLdapRealmAsync(ServiceFixture.ValidRequest());

        Assert.False(result.Succeeded);
        Assert.Contains("could not be saved", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("already exists", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(result.FieldErrors);
        Assert.Empty(fixture.Audit.AuditRecords);
    }

    [Fact]
    public async Task CreateAsync_MapsSerializationFailureToRetryableConflict()
    {
        await using var fixture = await ServiceFixture.CreateAsync(dbFactory: options =>
            new FailingSaveDbContext(options, new DbUpdateException(
                "could not serialize access",
                new PostgresException("could not serialize access due to concurrent update", "ERROR", "ERROR", "40001"))));

        var result = await fixture.Service.CreateLdapRealmAsync(ServiceFixture.ValidRequest());

        Assert.False(result.Succeeded);
        Assert.Contains("try again", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("already exists", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(fixture.Audit.AuditRecords);
    }

    private sealed class ServiceFixture : IAsyncDisposable
    {
        private ServiceFixture()
        {
        }

        public DbContextOptions<SealForgeDbContext> DbOptions { get; private init; } = null!;
        public AdminAuthRealmService Service { get; private init; } = null!;
        public UiAuditService Audit { get; private init; } = null!;
        public CountingSessionGuard Guard { get; private init; } = null!;
        public StubAdminAuthorizationService AdminAuth { get; private init; } = null!;

        public static async Task<ServiceFixture> CreateAsync(
            AdminActionAuthorization? authorization = null,
            SessionGuardResult? guardResult = null,
            Func<DbContextOptions<SealForgeDbContext>, SealForgeDbContext>? dbFactory = null)
        {
            var options = new DbContextOptionsBuilder<SealForgeDbContext>()
                .UseInMemoryDatabase($"ldap-realms-service-{Guid.NewGuid():N}")
                .Options;
            var audit = new UiAuditService();
            var adminAuth = new StubAdminAuthorizationService(
                authorization ?? new AdminActionAuthorization
                {
                    IsAdmin = true,
                    IsMfaAuthenticated = true,
                    IsMfaFresh = true,
                    AdminUserId = Guid.NewGuid().ToString()
                });
            var guard = new CountingSessionGuard(guardResult ?? new SessionGuardResult(true, null));

            var fixture = new ServiceFixture
            {
                DbOptions = options,
                Audit = audit,
                AdminAuth = adminAuth,
                Guard = guard,
                Service = new AdminAuthRealmService(
                    dbFactory?.Invoke(options) ?? new SealForgeDbContext(options),
                    adminAuth,
                    audit,
                    guard)
            };
            await using (var seed = new SealForgeDbContext(options))
            {
                await seed.AuthRealms.AddAsync(new AuthRealm(AuthRealm.LocalRealmName, "Local", isBuiltIn: true));
                await seed.SaveChangesAsync();
            }
            return fixture;
        }

        public static CreateLdapRealmRequest ValidRequest() => new(
            Name: "corp-eu",
            DisplayName: "Corporate EU",
            LdapServer: "ldap.corp.example",
            Port: "389",
            BaseDn: "DC=corp,DC=example",
            BindDn: null,
            BindSecret: null,
            SearchFilter: null);

        public async Task SeedLdapRealmAsync(string name)
        {
            await using var db = new SealForgeDbContext(DbOptions);
            db.AuthRealms.Add(new AuthRealm(name, "Existing realm", isBuiltIn: false));
            await db.SaveChangesAsync();
        }

        public async Task<int> CountLdapRealmsAsync()
        {
            await using var db = new SealForgeDbContext(DbOptions);
            return await db.AuthRealms.CountAsync(realm => !realm.IsBuiltIn);
        }

        public async ValueTask DisposeAsync()
        {
            await Task.CompletedTask;
        }
    }

    private sealed class StubAdminAuthorizationService(AdminActionAuthorization authorization)
        : IAdminActionAuthorizationService
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public Task<AdminActionAuthorization> GetCurrentAsync()
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult(authorization);
        }
    }

    private sealed class CountingSessionGuard(SessionGuardResult result) : ISessionAuthorizationGuard
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);
        public string? LastCategory { get; private set; }
        public bool LastRequireAdmin { get; private set; }
        public bool LastRequireMfaFresh { get; private set; }

        public Task<SessionGuardResult> AuthorizeAsync(
            string category,
            bool requireAdmin = true,
            bool requireMfaFresh = true,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            LastCategory = category;
            LastRequireAdmin = requireAdmin;
            LastRequireMfaFresh = requireMfaFresh;
            return Task.FromResult(result);
        }

        public Task<SessionGuardResult> AuthorizeAsync(
            ClaimsPrincipal principal,
            string category,
            bool requireAdmin = true,
            bool requireMfaFresh = true,
            CancellationToken cancellationToken = default)
            => AuthorizeAsync(category, requireAdmin, requireMfaFresh, cancellationToken);
    }

    private sealed class FailingSaveDbContext(
        DbContextOptions<SealForgeDbContext> options,
        Exception failure) : SealForgeDbContext(options)
    {
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => Task.FromException<int>(failure);
    }
}
