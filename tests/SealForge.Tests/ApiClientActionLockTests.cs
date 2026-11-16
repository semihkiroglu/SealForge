using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;
using SealForge.Web.Services;
using ApiClientsPage = SealForge.Web.Components.Pages.Admin.ApiClients.Index;

namespace SealForge.Tests;

public sealed class ApiClientActionLockTests
{
    [Fact]
    public async Task CreateClient_HoldsCreateAndCancelThroughAuthAndService_AndRejectsQueuedCallback()
    {
        var fixture = CreateFixture();
        fixture.Authorization.Gate = new TaskCompletionSource();
        fixture.Guard.Gate = new TaskCompletionSource();
        fixture.Guard.Entered = new TaskCompletionSource();

        await using var context = fixture.Context;
        var cut = context.Render<ApiClientsPage>();
        await OpenCreateDialog(cut, fixture.AdminUserId);
        FillCreateName(cut);

        var createClick = CreateDialogPrimary(cut).ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() =>
        {
            Assert.True(CreateDialogPrimary(cut).HasAttribute("disabled"));
            Assert.True(FindButton(cut, "Cancel").HasAttribute("disabled"));
        });

        // A click queued before the first render must not start a second create.
        CreateDialogPrimary(cut).Click();

        fixture.Authorization.Gate.SetResult();
        await fixture.Guard.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cut.WaitForAssertion(() =>
        {
            Assert.True(CreateDialogPrimary(cut).HasAttribute("disabled"));
            Assert.True(FindButton(cut, "Cancel").HasAttribute("disabled"));
        });

        fixture.Guard.Gate.SetResult();
        await createClick;

        cut.WaitForAssertion(() => Assert.Contains("API Client Created", cut.Markup));
        Assert.Equal(1, fixture.Credentials.CreateCalls);
        Assert.False(FindButton(cut, "Done").HasAttribute("disabled"));

        await cut.Find("[data-testid='api-clients-create-open']").ClickAsync(new MouseEventArgs());
        Assert.DoesNotContain("Expiry (optional)", cut.Markup);
    }

    [Fact]
    public async Task CreateClient_MfaCancelReleasesTheLockAndRetryCreatesOnce()
    {
        var fixture = CreateFixture();
        fixture.Authorization.Current = NonFreshAuthorization(fixture.AdminUserId);

        await using var context = fixture.Context;
        var cut = context.Render<ApiClientsPage>();
        await OpenCreateDialog(cut, fixture.AdminUserId);
        FillCreateName(cut);

        await CreateDialogPrimary(cut).ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='mfa-reverification-modal']")));
        Assert.True(CreateDialogPrimary(cut).HasAttribute("disabled"));
        Assert.True(FindCreateDialogButton(cut, "Cancel").HasAttribute("disabled"));

        await FindMfaButton(cut, "Cancel").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='mfa-reverification-modal']")));
        Assert.False(CreateDialogPrimary(cut).HasAttribute("disabled"));
        Assert.False(FindCreateDialogButton(cut, "Cancel").HasAttribute("disabled"));

        fixture.Authorization.Current = FreshAuthorization(fixture.AdminUserId);
        await CreateDialogPrimary(cut).ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("API Client Created", cut.Markup));
        Assert.Equal(1, fixture.Credentials.CreateCalls);
    }

    [Fact]
    public async Task CreateClient_MfaVerifiedResumeOwnsTheLockWhileTheModalIsHidden()
    {
        var fixture = CreateFixture();
        fixture.Authorization.Current = NonFreshAuthorization(fixture.AdminUserId);
        SetupMfaSuccess(context: fixture.Context);

        await using var context = fixture.Context;
        var cut = context.Render<ApiClientsPage>();
        await OpenCreateDialog(cut, fixture.AdminUserId);
        FillCreateName(cut);
        await CreateDialogPrimary(cut).ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='mfa-reverification-modal']")));
        fixture.Authorization.Current = FreshAuthorization(fixture.AdminUserId);
        fixture.Guard.Gate = new TaskCompletionSource();
        fixture.Guard.Entered = new TaskCompletionSource();

        cut.Find("[data-testid='mfa-reverification-modal'] input").Input("123456");
        var verifyClick = FindMfaButton(cut, "Verify").ClickAsync(new MouseEventArgs());
        await fixture.Guard.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(cut.FindAll("[data-testid='mfa-reverification-modal']"));
        cut.WaitForAssertion(() =>
        {
            Assert.True(CreateDialogPrimary(cut).HasAttribute("disabled"));
            Assert.True(FindCreateDialogButton(cut, "Cancel").HasAttribute("disabled"));
        });

        fixture.Guard.Gate.SetResult();
        await verifyClick;

        cut.WaitForAssertion(() => Assert.Contains("API Client Created", cut.Markup));
        Assert.Equal(1, fixture.Credentials.CreateCalls);
        Assert.False(FindButton(cut, "Done").HasAttribute("disabled"));
    }

    [Fact]
    public async Task CreateClient_StaleMfaCancelDoesNotReleaseHeldMutation()
    {
        var fixture = CreateFixture();
        fixture.Authorization.Current = NonFreshAuthorization(fixture.AdminUserId);
        SetupMfaSuccess(context: fixture.Context);

        await using var context = fixture.Context;
        var cut = context.Render<ApiClientsPage>();
        await OpenCreateDialog(cut, fixture.AdminUserId);
        FillCreateName(cut);

        await CreateDialogPrimary(cut).ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='mfa-reverification-modal']")));
        var staleCancel = cut
            .FindComponent<SealForge.Web.Components.Pages.Admin.MfaReVerificationModal>()
            .Instance.OnCancelled;

        fixture.Authorization.Current = FreshAuthorization(fixture.AdminUserId);
        fixture.Guard.Gate = new TaskCompletionSource();
        fixture.Guard.Entered = new TaskCompletionSource();

        cut.Find("[data-testid='mfa-reverification-modal'] input").Input("123456");
        var verifyClick = FindMfaButton(cut, "Verify").ClickAsync(new MouseEventArgs());
        await fixture.Guard.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(cut.FindAll("[data-testid='mfa-reverification-modal']"));

        await cut.InvokeAsync(() => staleCancel.InvokeAsync());

        cut.WaitForAssertion(() =>
        {
            Assert.True(CreateDialogPrimary(cut).HasAttribute("disabled"));
            Assert.True(FindCreateDialogButton(cut, "Cancel").HasAttribute("disabled"));
        });

        // A stale cancel must not let a second create start while the first is held.
        CreateDialogPrimary(cut).Click();

        fixture.Guard.Gate.SetResult();
        await verifyClick;

        cut.WaitForAssertion(() => Assert.Contains("API Client Created", cut.Markup));
        Assert.Equal(1, fixture.Credentials.CreateCalls);
    }

    [Fact]
    public async Task ManageActions_HoldTheDialogThroughServiceRefresh_AndRejectStaleCallbacksWhileKeyIsShown()
    {
        var fixture = CreateFixture(seedClient: true);
        fixture.Guard.Gate = new TaskCompletionSource();
        fixture.Guard.Entered = new TaskCompletionSource();

        await using var context = fixture.Context;
        var cut = context.Render<ApiClientsPage>();
        await FindButton(cut, "Details").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Disable API Client", cut.Markup));

        var toggleClick = FindButton(cut, "Disable API Client").ClickAsync(new MouseEventArgs());
        await fixture.Guard.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cut.WaitForAssertion(() =>
        {
            Assert.True(FindButton(cut, "Disable API Client").HasAttribute("disabled"));
            Assert.True(FindButton(cut, "Rotate Key").HasAttribute("disabled"));
            Assert.True(FindCloseManageButton(cut).HasAttribute("disabled"));
        });

        fixture.Guard.Gate.SetResult();
        await toggleClick;
        cut.WaitForAssertion(() => Assert.Contains("Enable API Client", cut.Markup));
        Assert.False(FindButton(cut, "Enable API Client").HasAttribute("disabled"));

        fixture.Guard.Gate = new TaskCompletionSource();
        fixture.Guard.Entered = new TaskCompletionSource();
        var rotateClick = FindButton(cut, "Rotate Key").ClickAsync(new MouseEventArgs());
        await fixture.Guard.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cut.WaitForAssertion(() => Assert.True(FindButton(cut, "Rotate Key").HasAttribute("disabled")));

        fixture.Guard.Gate.SetResult();
        await rotateClick;
        cut.WaitForAssertion(() => Assert.Contains("Key Rotated", cut.Markup));
        Assert.Equal(1, fixture.Credentials.RotateCalls);
        Assert.False(FindButton(cut, "Done").HasAttribute("disabled"));

        await FindButton(cut, "Rotate Key").ClickAsync(new MouseEventArgs());
        Assert.Equal(1, fixture.Credentials.RotateCalls);
    }

    [Fact]
    public async Task RotateKey_FailureReleasesTheManageLock()
    {
        var fixture = CreateFixture(seedClient: true);
        fixture.Guard.Result = new SessionGuardResult(false, "not authorized");

        await using var context = fixture.Context;
        var cut = context.Render<ApiClientsPage>();
        await FindButton(cut, "Details").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Rotate Key", cut.Markup));

        await FindButton(cut, "Rotate Key").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("API client not found or authorization failed.", cut.Markup));
        Assert.False(FindButton(cut, "Rotate Key").HasAttribute("disabled"));
        Assert.False(FindCloseManageButton(cut).HasAttribute("disabled"));
    }

    private static (BunitContext Context, GatedAdminAuthorizationService Authorization,
        GatedSessionGuard Guard, RecordingApiKeyCredentialService Credentials, Guid AdminUserId)
        CreateFixture(bool seedClient = false)
    {
        var context = UiRenderTestHelpers.CreateContext();
        UiRenderTestHelpers.SetUser(context, isAdmin: true);
        var options = UiRenderTestHelpers.AddDatabase(context);

        var admin = new User("Admin User", isAdmin: true);
        using (var db = new SealForgeDbContext(options))
        {
            db.Users.Add(admin);
            if (seedClient)
                db.ApiClients.Add(new ApiClient("CI Pipeline", "sf_prefix1", "hash", "submit"));
            db.SaveChanges();
        }

        var authorization = new GatedAdminAuthorizationService(admin.Id);
        var guard = new GatedSessionGuard();
        var credentials = new RecordingApiKeyCredentialService();
        context.Services.AddSingleton<IAdminActionAuthorizationService>(authorization);
        context.Services.AddSingleton<ISessionAuthorizationGuard>(guard);
        context.Services.AddSingleton<IApiKeyCredentialService>(credentials);
        context.Services.AddSingleton<IAuditService>(new UiAuditService());
        context.Services.AddScoped<AdminApiClientService, AdminApiClientService>();
        return (context, authorization, guard, credentials, admin.Id);
    }

    private static async Task OpenCreateDialog(IRenderedComponent<ApiClientsPage> cut, Guid ownerId)
    {
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='api-clients-create-open']")));
        var createButton = cut.Find("[data-testid='api-clients-create-open']");
        Assert.Equal("Create", createButton.TextContent.Trim());
        await createButton.ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("Expiry (optional)", cut.Markup));

        var ownerSelect = cut.FindComponents<MudSelect<string>>()
            .Single(select => select.Instance.Label == "Owner");
        await cut.InvokeAsync(() => ownerSelect.Instance.ValueChanged.InvokeAsync(ownerId.ToString()));
    }

    private static void FillCreateName(IRenderedComponent<ApiClientsPage> cut)
        => cut.Find("input[placeholder='e.g. CI Pipeline']").Input("CI Pipeline");

    private static AngleSharp.Dom.IElement CreateDialogPrimary(IRenderedComponent<ApiClientsPage> cut)
        => cut.FindAll(".sf-dialog-card button").Last();

    private static AngleSharp.Dom.IElement FindButton(IRenderedComponent<ApiClientsPage> cut, string text)
        => cut.FindAll("button").Single(button => button.TextContent.Trim() == text);

    private static AngleSharp.Dom.IElement FindCreateDialogButton(IRenderedComponent<ApiClientsPage> cut, string text)
        => cut.FindAll(".sf-dialog-card:not(.sf-mfa-modal) button")
            .Single(button => button.TextContent.Trim() == text);

    private static AngleSharp.Dom.IElement FindMfaButton(IRenderedComponent<ApiClientsPage> cut, string text)
        => cut.FindAll(".sf-mfa-modal button").Single(button => button.TextContent.Trim() == text);

    private static AngleSharp.Dom.IElement FindCloseManageButton(IRenderedComponent<ApiClientsPage> cut)
        => cut.Find("button[aria-label='Close API client details']");

    private static void SetupMfaSuccess(BunitContext context)
    {
        context.JSInterop
            .Setup<MfaReVerificationClientResult>("SealForge.mfaReverify", _ => true)
            .SetResult(new MfaReVerificationClientResult(true, false, 1, 1, "ok"));
    }

    private static AdminActionAuthorization FreshAuthorization(Guid adminUserId) => new()
    {
        IsAdmin = true,
        IsMfaAuthenticated = true,
        IsMfaFresh = true,
        AdminUserId = adminUserId.ToString()
    };

    private static AdminActionAuthorization NonFreshAuthorization(Guid adminUserId) => new()
    {
        IsAdmin = true,
        IsMfaAuthenticated = true,
        IsMfaFresh = false,
        AdminUserId = adminUserId.ToString()
    };

    private sealed class GatedAdminAuthorizationService(Guid adminUserId) : IAdminActionAuthorizationService
    {
        public AdminActionAuthorization Current { get; set; } = FreshAuthorization(adminUserId);

        public TaskCompletionSource? Gate { get; set; }

        public Task<AdminActionAuthorization> GetCurrentAsync()
            => Gate is null ? Task.FromResult(Current) : Await(Gate.Task, Current);

        private static async Task<AdminActionAuthorization> Await(Task gate, AdminActionAuthorization result)
        {
            await gate;
            return result;
        }
    }

    private sealed class GatedSessionGuard : ISessionAuthorizationGuard
    {
        public TaskCompletionSource? Gate { get; set; }

        public TaskCompletionSource Entered { get; set; } = new();

        public SessionGuardResult Result { get; set; } = new(true, null);

        public Task<SessionGuardResult> AuthorizeAsync(
            string category,
            bool requireAdmin = true,
            bool requireMfaFresh = true,
            CancellationToken cancellationToken = default)
            => RunAsync();

        public Task<SessionGuardResult> AuthorizeAsync(
            ClaimsPrincipal principal,
            string category,
            bool requireAdmin = true,
            bool requireMfaFresh = true,
            CancellationToken cancellationToken = default)
            => RunAsync();

        private async Task<SessionGuardResult> RunAsync()
        {
            Entered.TrySetResult();
            if (Gate is not null)
                await Gate.Task;
            return Result;
        }
    }

    private sealed class RecordingApiKeyCredentialService : IApiKeyCredentialService
    {
        public int CreateCalls { get; private set; }

        public int RotateCalls { get; private set; }

        public ApiKeyCredentialResult CreateKey(string name, string? scopes = null)
        {
            CreateCalls++;
            var prefix = $"sf_create{CreateCalls}";
            var client = new ApiClient(name, prefix, "hash", scopes);
            return new ApiKeyCredentialResult("plaintext-create-key", prefix, "hash", client);
        }

        public ApiKeyCredentialResult RotateKey(ApiClient client)
        {
            RotateCalls++;
            var prefix = $"sf_rotate{RotateCalls}";
            client.RotateKey(prefix, "hash");
            return new ApiKeyCredentialResult("plaintext-rotate-key", prefix, "hash", client);
        }
    }
}
