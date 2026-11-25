using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Web.Auth;
using SealForge.Web.Components.Pages;
using SealForge.Web.Components.Shared;
using SealForge.Web.Services;

namespace SealForge.Tests;

public sealed class EnrollmentTransitionLockTests
{
    [Fact]
    public async Task Setup_ContinueToLoginStaysLockedUntilTheNewPageArrives()
    {
        await using var context = CreateContext(setup: true);
        var navigation = (PendingNavigation)context.Services.GetRequiredService<NavigationManager>();
        var cut = context.Render<Setup>();
        await Update(cut, "_activeIndex", 3);
        var proceed = FindButton(cut, "Continue to Login");
        await Click(cut, proceed);

        Assert.True(FindButton(cut, "Continue to Login").Disabled);
        await Click(cut, proceed);
        Assert.Equal(new[] { "/login" }, navigation.Requests);
    }

    [Fact]
    public async Task Setup_ContinueNavigationFailureAllowsRetry()
    {
        await using var context = CreateContext(setup: true);
        var navigation = (PendingNavigation)context.Services.GetRequiredService<NavigationManager>();
        navigation.Fail = true;
        var cut = context.Render<Setup>();
        await Update(cut, "_activeIndex", 3);
        await Click(cut, FindButton(cut, "Continue to Login"));

        Assert.Contains("Unable to start navigation", cut.Markup);
        Assert.False(FindButton(cut, "Continue to Login").Disabled);
        navigation.Fail = false;
        await Click(cut, FindButton(cut, "Continue to Login"));
        Assert.Single(navigation.Requests);
    }

    [Fact]
    public async Task Setup_AnAlreadyCompletedStepRejectsAnOldQueuedCallback()
    {
        await using var context = CreateContext(setup: true);
        var cut = context.Render<Setup>();
        await Update(cut, "_activeIndex", 1);
        await Update(cut, "InfoMessage", "The next step is ready.");
        var old = typeof(Setup).GetMethod("ValidateCodeAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await cut.InvokeAsync(() => (Task)old.Invoke(cut.Instance, null)!);
        cut.Render();

        Assert.DoesNotContain("Please enter the setup code", cut.Markup);
        Assert.Equal("The next step is ready.", typeof(Setup)
            .GetProperty("InfoMessage", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cut.Instance));
        Assert.False(FindButton(cut, "Continue to TOTP Setup").Disabled);
    }

    [Fact]
    public async Task Reenroll_SuccessEnablesRecoveryViewButLocksItsContinueDuringNavigation()
    {
        await using var context = CreateContext();
        var cut = context.Render<MfaReenroll>();
        await Update(cut, "verificationCode", "123456");
        var oldVerify = FindButton(cut, "Verify & Complete");
        await Click(cut, oldVerify);

        Assert.Contains("MFA Setup Complete", cut.Markup);
        var proceed = FindButton(cut, "Continue to Application");
        Assert.False(proceed.Disabled);
        var db = context.Services.GetRequiredService<SealForgeDbContext>();
        var recoveryIds = await db.RecoveryCodes.Select(code => code.Id).ToArrayAsync();
        await Click(cut, oldVerify);
        Assert.Equal(recoveryIds.Order(), (await db.RecoveryCodes.Select(code => code.Id).ToArrayAsync()).Order());

        await Click(cut, proceed);
        Assert.All(cut.FindComponents<MudButton>(), button => Assert.True(button.Instance.Disabled));
        await Click(cut, proceed);
        Assert.Equal(new[] { "/auth/mfa-reenroll-complete" },
            ((PendingNavigation)context.Services.GetRequiredService<NavigationManager>()).Requests);
    }

    [Fact]
    public async Task Reenroll_LogoutCannotBeRepeatedWhileTheDestinationIsPending()
    {
        await using var context = CreateContext(enrolled: true);
        var cut = context.Render<MfaReenroll>();
        var logout = FindButton(cut, "Log Out and Return to Login");
        await Click(cut, logout);
        Assert.True(FindButton(cut, "Log Out and Return to Login").Disabled);
        await Click(cut, logout);
        Assert.Equal(new[] { "/auth/signout" },
            ((PendingNavigation)context.Services.GetRequiredService<NavigationManager>()).Requests);
    }

    [Fact]
    public async Task Reenroll_NavigationFailureRestoresTheRecoveryActions()
    {
        await using var context = CreateContext();
        var navigation = (PendingNavigation)context.Services.GetRequiredService<NavigationManager>();
        var cut = context.Render<MfaReenroll>();
        await Update(cut, "verificationCode", "123456");
        await Click(cut, FindButton(cut, "Verify & Complete"));
        navigation.Fail = true;
        await Click(cut, FindButton(cut, "Continue to Application"));

        Assert.Contains("Unable to start navigation", cut.Markup);
        Assert.False(FindButton(cut, "Continue to Application").Disabled);
        navigation.Fail = false;
        await Click(cut, FindButton(cut, "Continue to Application"));
        Assert.Single(navigation.Requests);
    }

    [Fact]
    public async Task EnrollmentPanel_StartOverIsUnavailableDuringVerification()
    {
        await using var context = UiRenderTestHelpers.CreateContext();
        var cut = context.Render<MfaEnrollmentPanel>(parameters => parameters
            .Add(panel => panel.IsVerifying, true)
            .Add(panel => panel.OnStartOver, () => { }));
        Assert.True(FindButton(cut, "Start Over").Disabled);
    }

    private static MudButton FindButton<T>(IRenderedComponent<T> cut, string text) where T : ComponentBase
        => cut.FindComponents<MudButton>().Single(button =>
            button.Find("span.mud-button-label").TextContent.Trim() == text).Instance;

    private static Task Click<T>(IRenderedComponent<T> cut, MudButton button) where T : ComponentBase
        => cut.InvokeAsync(() => button.OnClick.InvokeAsync());

    private static async Task Update<T>(IRenderedComponent<T> cut, string name, object value) where T : ComponentBase
    {
        await cut.InvokeAsync(() =>
        {
            var property = typeof(T).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (property is not null)
                property.SetValue(cut.Instance, value);
            else
                typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(cut.Instance, value);
        });
        cut.Render();
    }

    private static BunitContext CreateContext(bool setup = false, bool enrolled = false)
    {
        var context = UiRenderTestHelpers.CreateContext();
        var options = UiRenderTestHelpers.AddDatabase(context);
        var user = new User("Enrollment Test");
        Guid realmId = Guid.Empty;
        if (!setup)
        {
            using var db = new SealForgeDbContext(options);
            var realm = new AuthRealm("Local", AuthRealmProviderType.Local);
            db.AuthRealms.Add(realm);
            db.Users.Add(user);
            var identity = new UserIdentity("etest", realm, "hashed");
            user.AddIdentity(identity);
            db.SaveChanges();
            realmId = realm.Id;
            var mfa = new MfaState(user.Id);
            if (enrolled)
                mfa.MarkEnrolled(new TestSecretProtector().Protect("JBSWY3DPEHPK3PXP"));
            db.MfaStates.Add(mfa);
            db.SaveChanges();
        }
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(AuthConstants.AdminUserIdClaim, user.Id.ToString()),
                new Claim(AuthConstants.RealmIdClaim, realmId.ToString())
            ], "SyntheticTest"));
        UiRenderTestHelpers.AddHttpContext(context, principal);
        context.Services.AddSingleton<NavigationManager>(new PendingNavigation());
        context.Services.AddSingleton<ISecretProtector>(new TestSecretProtector());
        context.Services.AddSingleton<ITotpVerificationService>(new AcceptingTotp());
        context.Services.AddSingleton<IAuditService>(new UiAuditService());
        if (setup)
        {
            context.Services.AddSingleton(sp => new InitialSetupService(
                NullLogger<InitialSetupService>.Instance, sp.GetRequiredService<ISecretProtector>()));
            context.Services.AddSingleton(
                (InitialSetupRestoreService)RuntimeHelpers.GetUninitializedObject(typeof(InitialSetupRestoreService)));
            context.Services.AddSingleton<ILogger<Setup>>(NullLogger<Setup>.Instance);
        }
        return context;
    }

    private sealed class AcceptingTotp : ITotpVerificationService
    {
        public TotpVerificationResult VerifyEnrollmentCode(string secret, string code)
            => new(TotpVerificationOutcome.Accepted, 1);
        public Task<TotpVerificationResult> VerifyAndConsumeAsync(Guid id, string code, CancellationToken cancellationToken = default)
            => Task.FromResult(new TotpVerificationResult(TotpVerificationOutcome.Accepted, 1));
    }

    private sealed class PendingNavigation : NavigationManager
    {
        public List<string> Requests { get; } = [];
        public bool Fail { get; set; }
        public PendingNavigation() => Initialize("http://localhost/", "http://localhost/setup");
        protected override void NavigateToCore(string uri, bool forceLoad)
        {
            if (Fail)
                throw new InvalidOperationException("Navigation could not be started");
            Requests.Add(uri);
        }
    }
}
